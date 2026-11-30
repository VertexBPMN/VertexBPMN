using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VertexBPMN.Application;

/// <summary>Submits configured HTTP agent jobs and consumes their single-use status tickets.</summary>
public sealed class McpAgentExchange : IDisposable
{
    private const int MaximumPending = 128;
    private const long MaximumResponseBytes = 1024 * 1024;
    private readonly HttpClient _client;
    private readonly SocketsHttpHandler? _ownedHandler;
    private readonly TimeSpan _timeout;
    private readonly TimeSpan _pollInterval;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Pending> _requests = new(StringComparer.Ordinal);
    private readonly Timer _expiry;
    private int _submitting;
    private bool _disposed;

    public McpAgentExchange(HttpClient? client = null, TimeSpan? timeout = null, TimeSpan? pollInterval = null)
    {
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(250);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_timeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(_timeout, TimeSpan.FromMinutes(5));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_pollInterval, TimeSpan.Zero);
        if (client is null)
        {
            _ownedHandler = new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2) };
            _client = new HttpClient(_ownedHandler, disposeHandler: false);
        }
        else
        {
            _client = client;
        }
        _expiry = new Timer(_ => Expire(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public async Task<JsonNode> CallAsync(Uri endpoint, JsonNode input, CancellationToken cancellationToken) =>
        (await SubmitAsync(endpoint, input, cancellationToken)).Data;

    public async Task<JsonNode> ExecuteAsync(Uri endpoint, JsonNode input, CancellationToken cancellationToken)
    {
        var (data, ticket) = await SubmitAsync(endpoint, input, cancellationToken);
        return ticket is null ? data : await WaitAsync(ticket, cancellationToken);
    }

    private async Task<(JsonNode Data, string? Ticket)> SubmitAsync(Uri endpoint, JsonNode input, CancellationToken cancellationToken)
    {
        using var lifetime = BeginOperation(cancellationToken);
        lifetime.CancelAfter(_timeout);
        lock (_gate)
        {
            if (_requests.Count + _submitting >= MaximumPending)
            {
                throw new InvalidOperationException("Agent job capacity exceeded.");
            }
            _submitting++;
        }
        try
        {
            return await PostAsync(endpoint, input, lifetime.Token);
        }
        finally
        {
            lock (_gate) { _submitting--; }
        }
    }

    private async Task<(JsonNode Data, string? Ticket)> PostAsync(Uri endpoint, JsonNode input, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(input) };
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is { } final && !SameOrigin(endpoint, final))
        {
            throw new InvalidDataException("Agent response changed origin.");
        }
        var json = await ReadJsonAsync(response, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Accepted)
        {
            return (json, null);
        }
        var id = json["correlationId"]?.GetValue<string>();
        if (id is not { Length: > 0 and <= 256 } || response.Headers.Location is not { } location ||
            !Uri.TryCreate(endpoint, location, out var status) || !SameOrigin(endpoint, status) ||
            !string.IsNullOrEmpty(status.UserInfo) || !string.IsNullOrEmpty(status.Fragment))
        {
            throw new InvalidDataException("An accepted agent job requires a correlation ID and same-origin status location.");
        }
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_requests.Values.Any(job => job.Status == status ||
                    (job.RemoteId.Equals(id, StringComparison.Ordinal) && SameOrigin(job.Status, status))))
            {
                throw new InvalidOperationException("Duplicate remote agent job.");
            }
            var ticket = Guid.NewGuid().ToString("N");
            _requests.Add(ticket, new Pending(id, status, DateTimeOffset.UtcNow + _timeout));
            if (_requests.Count == 1)
            {
                _expiry.Change(_pollInterval, _pollInterval);
            }
            return (new JsonObject { ["correlationId"] = ticket, ["status"] = "accepted" }, ticket);
        }
    }

    public async Task<JsonNode> WaitAsync(string ticket, CancellationToken cancellationToken)
    {
        using var lifetime = BeginOperation(cancellationToken);
        var job = Claim(ticket);
        try
        {
            var remaining = job.Deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException("Agent job expired.");
            }
            lifetime.CancelAfter(remaining);
            return await PollAsync(job, lifetime.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && !_shutdown.IsCancellationRequested)
        {
            throw new TimeoutException("Agent did not complete before the deadline.", ex);
        }
        finally
        {
            lock (_gate)
            {
                _requests.Remove(ticket);
            }
        }
    }

    private Pending Claim(string ticket)
    {
        lock (_gate)
        {
            if (!_requests.TryGetValue(ticket, out var job) || job.Claimed)
            {
                throw new KeyNotFoundException("Unknown, expired or already consumed agent ticket.");
            }
            job.Claimed = true;
            return job;
        }
    }

    private async Task<JsonNode> PollAsync(Pending job, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            using var response = await _client.GetAsync(job.Status, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri is { } final && !SameOrigin(job.Status, final))
            {
                throw new InvalidDataException("Agent status response changed origin.");
            }
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                await Task.Delay(_pollInterval, cancellationToken);
                continue;
            }
            var json = await ReadJsonAsync(response, cancellationToken);
            if (response.StatusCode != HttpStatusCode.OK || json is not JsonObject result || !result.ContainsKey("result") ||
                !string.Equals(result["correlationId"]?.GetValue<string>(), job.RemoteId, StringComparison.Ordinal))
            {
                throw new InvalidDataException("Agent status response does not identify the submitted job and its result.");
            }
            return result;
        }
        throw new OperationCanceledException(cancellationToken);
    }

    private static async Task<JsonNode> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await response.Content.LoadIntoBufferAsync(MaximumResponseBytes, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonNode.ParseAsync(stream, cancellationToken: cancellationToken) ?? throw new JsonException("Empty agent response.");
    }

    private static bool SameOrigin(Uri left, Uri right) =>
        Uri.Compare(left, right, UriComponents.SchemeAndServer, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) == 0;

    private CancellationTokenSource BeginOperation(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        }
    }

    private void Expire()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            var now = DateTimeOffset.UtcNow;
            foreach (var pair in _requests)
            {
                if (pair.Value.Deadline <= now && !pair.Value.Claimed)
                {
                    _requests.Remove(pair.Key);
                }
            }
            if (_requests.Count == 0)
            {
                _expiry.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _requests.Clear();
        }
        _expiry.Dispose();
        _shutdown.Cancel();
        _shutdown.Dispose();
        if (_ownedHandler is not null)
        {
            _client.Dispose();
            _ownedHandler.Dispose();
        }
    }

    private sealed record Pending(string RemoteId, Uri Status, DateTimeOffset Deadline)
    {
        internal bool Claimed { get; set; }
    }
}
