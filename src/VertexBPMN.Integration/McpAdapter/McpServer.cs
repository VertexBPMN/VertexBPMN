using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Json;

namespace VertexBPMN.McpAdapter;

internal sealed class McpServer(HttpClient runtime, IHttpContextAccessor context, ILogger<McpServer> logger)
{
    private static readonly JsonElement Null = JsonSerializer.SerializeToElement<object?>(null);

    public async Task<McpResponse> HandleJsonRpcAsync(string json, ClaimsPrincipal user, bool allowStreaming, CancellationToken cancellationToken)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return Error(Null, -32700, "Invalid JSON.");
        }

        using (document)
        {
            var request = document.RootElement;
            if (request.ValueKind != JsonValueKind.Object ||
                !request.TryGetProperty("jsonrpc", out var version) || version.ValueKind != JsonValueKind.String || !version.ValueEquals("2.0") ||
                !request.TryGetProperty("method", out var method) || method.ValueKind != JsonValueKind.String)
            {
                return Error(Null, -32600, "Invalid JSON-RPC request.");
            }
            var id = request.TryGetProperty("id", out var requestId) ? requestId : Null;
            if (id.ValueKind is not (JsonValueKind.Null or JsonValueKind.Number or JsonValueKind.String))
            {
                return Error(Null, -32600, "Invalid JSON-RPC id.");
            }
            var parameters = request.TryGetProperty("params", out var value) ? value : Null;
            try
            {
                return await DispatchAsync(id, method.GetString()!, parameters, user, allowStreaming, cancellationToken);
            }
            catch (RpcException ex)
            {
                return Error(id, ex.Code, ex.Message);
            }
            catch (HttpRequestException ex)
            {
                // Sensitive backend response bodies and caller credentials stay out of the JSON-RPC error.
                if (logger.IsEnabled(LogLevel.Warning))
                {
                    logger.LogWarning("Runtime API request failed with HTTP status {StatusCode}", ex.StatusCode);
                }
                return ex.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => Error(id, -32003, "Access denied."),
                    HttpStatusCode.NotFound => Error(id, -32004, "Resource not found."),
                    HttpStatusCode.BadRequest => Error(id, -32602, "Invalid runtime request."),
                    HttpStatusCode.Conflict => Error(id, -32009, "History changed. Replay from the first page using event IDs."),
                    _ => Error(id, -32000, "Runtime API request failed.")
                };
            }
            catch (JsonException)
            {
                return Error(id, -32000, "Invalid runtime API response.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Error(id, -32000, "Runtime API request timed out.");
            }
        }
    }

    private async Task<McpResponse> DispatchAsync(JsonElement id, string method, JsonElement parameters, ClaimsPrincipal user,
        bool allowStreaming, CancellationToken cancellationToken)
    {
        var tenant = Authorize(user, method, parameters);
        var bearer = CallerCredential();
        switch (method)
        {
            case "bpmn.listProcesses":
                var definitions = await ReadRuntimeAsync($"api/vertex/process-definition?tenantId={Uri.EscapeDataString(tenant)}", bearer, cancellationToken);
                var keys = definitions.EnumerateArray().Where(def => BelongsToTenant(def, tenant))
                    .Select(def => def.GetProperty("key").GetString()).Distinct(StringComparer.Ordinal);
                return Success(id, keys);
            case "bpmn.startInstance":
                var key = RequiredString(parameters, "processKey");
                var variables = Variables(parameters);
                var instance = await ReadRuntimeAsync("api/runtime/start", bearer, cancellationToken,
                    new { processDefinitionKey = key, variables, tenantId = tenant });
                RequireTenant(instance, tenant);
                return Success(id, new { instanceId = instance.GetProperty("id").GetGuid() }, "started");
            case "bpmn.getInstanceState":
                var instanceId = InstanceId(parameters);
                var state = await GetInstanceAsync(instanceId, tenant, bearer, cancellationToken);
                return Success(id, state);
            case "bpmn.sendInstanceEvent":
                var target = InstanceId(parameters);
                var eventName = RequiredString(parameters, "type");
                await GetInstanceAsync(target, tenant, bearer, cancellationToken);
                var correlation = await ReadRuntimeAsync("api/vertex/message", bearer, cancellationToken,
                    new { messageName = eventName, processInstanceId = target, tenantId = tenant, variables = Variables(parameters) });
                if (!correlation.GetProperty("resultType").ValueEquals("correlated") ||
                    correlation.GetProperty("processInstanceId").GetGuid() != target)
                {
                    throw new RpcException(-32004, "No matching instance subscription.");
                }
                return Success(id, "event sent");
            case "bpmn.instanceEvent":
                var subscribedId = InstanceId(parameters);
                var cursor = OptionalCursor(parameters);
                var firstPage = await ReadPageAsync(subscribedId, cursor, bearer, cancellationToken);
                return allowStreaming
                    ? Success(id, "subscribed") with { Events = StreamEventsAsync(subscribedId, firstPage, bearer, cancellationToken) }
                    : Success(id, firstPage);
            default:
                return Error(id, -32601, "Method not found.");
        }
    }

    private static string Authorize(ClaimsPrincipal user, string method, JsonElement parameters)
    {
        var tenant = user.FindFirstValue("tenant_id");
        var canWrite = user.IsInRole("ProcessManager") || user.IsInRole("Admin");
        if (user.Identity?.IsAuthenticated != true || string.IsNullOrWhiteSpace(tenant) ||
            (!canWrite && !user.IsInRole("ReadOnly")))
        {
            throw new RpcException(-32003, "Access denied.");
        }
        if (parameters.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
        {
            throw new RpcException(-32602, "Expected a parameter object.");
        }
        if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("tenantId", out var requestedTenant)
            && (requestedTenant.ValueKind != JsonValueKind.String || !requestedTenant.ValueEquals(tenant)))
        {
            throw new RpcException(-32003, "Access denied.");
        }
        if (!canWrite && method is "bpmn.startInstance" or "bpmn.sendInstanceEvent")
        {
            throw new RpcException(-32003, "Access denied.");
        }
        return tenant;
    }

    private AuthenticationHeaderValue CallerCredential()
    {
        if (!AuthenticationHeaderValue.TryParse(context.HttpContext?.Request.Headers.Authorization.ToString(), out var bearer) ||
            !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(bearer.Parameter))
        {
            throw new RpcException(-32003, "Access denied.");
        }
        return bearer;
    }

    private async Task<JsonElement> GetInstanceAsync(Guid id, string tenant, AuthenticationHeaderValue bearer, CancellationToken cancellationToken)
    {
        JsonElement instance;
        try
        {
            instance = await ReadRuntimeAsync($"api/runtime/{id:D}", bearer, cancellationToken);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
        {
            throw new RpcException(-32004, "Resource not found.");
        }
        RequireTenant(instance, tenant);
        return instance;
    }

    private Task<JsonElement> ReadPageAsync(Guid instanceId, string? after, AuthenticationHeaderValue bearer, CancellationToken cancellationToken)
    {
        var uri = $"api/history/by-process-instance/{instanceId:D}/page";
        if (after is not null)
        {
            uri += $"?after={Uri.EscapeDataString(after)}";
        }
        return ReadRuntimeAsync(uri, bearer, cancellationToken);
    }

    private async IAsyncEnumerable<JsonElement> StreamEventsAsync(Guid id, JsonElement page, AuthenticationHeaderValue bearer,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var events = page.GetProperty("events");
            foreach (var item in events.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return item;
            }
            if (events.GetArrayLength() == 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
            var next = page.TryGetProperty("nextCursor", out var cursor) ? cursor.GetString() : null;
            try
            {
                page = await ReadPageAsync(id, next, bearer, cancellationToken);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
            {
                // History is append-only, but another transaction can commit a timestamp behind
                // our cursor. Replaying stable IDs keeps the stream at-least-once with bounded memory.
                page = await ReadPageAsync(id, null, bearer, cancellationToken);
            }
        }
    }

    private async Task<JsonElement> ReadRuntimeAsync(string uri, AuthenticationHeaderValue bearer,
        CancellationToken cancellationToken, object? body = null)
    {
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, uri);
        request.Headers.Authorization = bearer;
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }
        using var response = await runtime.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
    }

    private static string RequiredString(JsonElement parameters, string name)
    {
        if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty(name, out var value) ||
            value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new RpcException(-32602, $"Invalid parameter '{name}'.");
        }
        return value.GetString()!;
    }

    private static Guid InstanceId(JsonElement parameters) => Guid.TryParse(RequiredString(parameters, "instanceId"), out var id)
        ? id : throw new RpcException(-32602, "Invalid parameter 'instanceId'.");

    private static string? OptionalCursor(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("after", out var after) || after.ValueKind == JsonValueKind.Null)
        {
            return null;
        }
        return after.ValueKind == JsonValueKind.String && after.GetString() is { Length: > 0 and <= 64 } cursor
            ? cursor : throw new RpcException(-32602, "Invalid parameter 'after'.");
    }

    private static JsonElement Variables(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("variables", out var variables))
        {
            return Null;
        }
        return variables.ValueKind is JsonValueKind.Null or JsonValueKind.Object
            ? variables : throw new RpcException(-32602, "Invalid parameter 'variables'.");
    }

    private static bool BelongsToTenant(JsonElement item, string tenant) =>
        item.TryGetProperty("tenantId", out var value) && value.ValueKind == JsonValueKind.String && value.ValueEquals(tenant);

    private static void RequireTenant(JsonElement item, string tenant)
    {
        if (!BelongsToTenant(item, tenant))
        {
            throw new RpcException(-32004, "Resource not found.");
        }
    }

    private static McpResponse Error(JsonElement id, int code, string message) =>
        new(JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id, error = new { code, message } }));

    private static McpResponse Success(JsonElement id, object result, string status = "ok") =>
        new(JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id, result, status = new { status } }));

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "S3871", Justification = "The dispatcher catches these errors and returns JSON-RPC responses before control reaches a caller.")]
    private sealed class RpcException(int code, string message) : Exception(message)
    {
        internal int Code { get; } = code;
    }
}
