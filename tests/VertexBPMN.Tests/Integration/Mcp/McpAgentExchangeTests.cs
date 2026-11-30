using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using VertexBPMN.Application;

namespace VertexBPMN.Tests.Integration.Mcp;

public sealed class McpAgentExchangeTests
{
    private static readonly Uri Endpoint = new("https://agent.invalid/jobs");

    [Fact]
    public async Task OutOfOrderRemoteResponsesReachTheirOwnCallerOnce()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new AgentHandler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                var input = await request.Content!.ReadFromJsonAsync<JsonObject>(ct);
                return Accepted(input!["label"]!.GetValue<string>());
            }
            var id = request.RequestUri!.Segments[^1];
            if (id == "alpha")
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(ct);
            }
            return Completed(id);
        });
        using var client = new HttpClient(handler);
        using var exchange = new McpAgentExchange(client);
        var ct = TestContext.Current.CancellationToken;
        var a = await TicketAsync(exchange, "alpha", ct);
        var b = await TicketAsync(exchange, "beta", ct);
        Assert.NotEqual(a, b, StringComparer.Ordinal);
        var first = exchange.WaitAsync(a, ct);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => exchange.WaitAsync(a, ct));
        var second = await exchange.WaitAsync(b, ct);
        Assert.Equal("beta", second["result"]!.GetValue<string>());
        Assert.False(first.IsCompleted);
        release.SetResult();
        Assert.Equal("alpha", (await first)["result"]!.GetValue<string>());
        await Assert.ThrowsAsync<KeyNotFoundException>(() => exchange.WaitAsync(b, ct));
    }

    [Fact]
    public async Task CancellationAndTimeoutReleaseTheTicket()
    {
        var polling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new AgentHandler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Post) { return Accepted("waiting"); }
            polling.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Completed("waiting");
        });
        using var client = new HttpClient(handler);
        using var exchange = new McpAgentExchange(client, TimeSpan.FromSeconds(2));
        var ct = TestContext.Current.CancellationToken;
        var cancelled = await TicketAsync(exchange, "cancel", ct);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = exchange.WaitAsync(cancelled, stop.Token);
        await polling.Task.WaitAsync(ct);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => exchange.WaitAsync(cancelled, ct));
        var expired = await TicketAsync(exchange, "timeout", ct);
        await Assert.ThrowsAsync<TimeoutException>(() => exchange.WaitAsync(expired, ct));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => exchange.WaitAsync(expired, ct));
    }

    [Fact]
    public async Task RejectsCrossOriginStatusAndMismatchedRemoteCorrelation()
    {
        using var handler = new AgentHandler((request, _) =>
        {
            var location = request.RequestUri!.Query.Length > 0 ? new Uri("https://other.invalid/status") : null;
            return Task.FromResult(request.Method == HttpMethod.Get ? Completed("another-job") : Accepted("safe", location));
        });
        using var client = new HttpClient(handler);
        using var exchange = new McpAgentExchange(client);
        var ct = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<InvalidDataException>(() => exchange.CallAsync(new Uri(Endpoint, "?redirect"), new JsonObject(), ct));
        var ticket = await TicketAsync(exchange, "one", ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => TicketAsync(exchange, "duplicate", ct));
        await Assert.ThrowsAsync<InvalidDataException>(() => exchange.WaitAsync(ticket, ct));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => exchange.WaitAsync(ticket, ct));
    }

    private static async Task<string> TicketAsync(McpAgentExchange exchange, string label, CancellationToken ct)
    {
        var accepted = await exchange.CallAsync(Endpoint, new JsonObject { ["label"] = label }, ct);
        return accepted["correlationId"]!.GetValue<string>();
    }

    private static HttpResponseMessage Completed(string id) => new(HttpStatusCode.OK)
    {
        Content = JsonContent.Create(new { correlationId = id, result = id })
    };

    private static HttpResponseMessage Accepted(string id, Uri? location = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Accepted) { Content = JsonContent.Create(new { correlationId = id }) };
        response.Headers.Location = location ?? new Uri(Endpoint, "status/" + id);
        return response;
    }

    private sealed class AgentHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
