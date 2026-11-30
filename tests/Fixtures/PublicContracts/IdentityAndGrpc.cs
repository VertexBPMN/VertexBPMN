using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Grpc.Core;
using Grpc.Net.Client;
using V = VertexBPMN.Api.Grpc;
using M = VertexBPMN.Api.Grpc.Mcp;

namespace VertexBPMN.PublicContracts;

internal sealed partial class Probe
{
    private async Task<JsonElement> RequestAsync(HttpMethod method, string path, object? body = null, HttpStatusCode? expected = null, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) { request.Content = JsonContent.Create(body); }
        if (idempotencyKey is not null) { request.Headers.Add("Idempotency-Key", idempotencyKey); }
        using var response = await api.SendAsync(request);
        if (expected.HasValue) { Require(response.StatusCode == expected, $"Unexpected {method} {path} status {(int)response.StatusCode}."); }
        else { response.EnsureSuccessStatusCode(); }
        var content = await response.Content.ReadAsStringAsync();
        return content.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(content);
    }

    private async Task IdentityAsync()
    {
        var createdTenant = await RequestAsync(HttpMethod.Post, "api/tenant", new { name = Key("identity") });
        var id = createdTenant.GetProperty("id").GetString()!;
        Require((await RequestAsync(HttpMethod.Get, "api/tenant")).EnumerateArray().Any(x => x.GetProperty("id").GetString() == id), "Created tenant missing.");
        await RequestAsync(HttpMethod.Put, "api/tenant/" + id, new { id, name = "Updated" });
        Require((await RequestAsync(HttpMethod.Get, "api/tenant/" + id)).GetProperty("name").GetString() == "Updated", "Tenant name did not change.");
        var userPath = "api/vertex/user";
        var user = await RequestAsync(HttpMethod.Post, userPath, new { username = Key("user"), email = "one@example.invalid", tenantId = id });
        var userId = user.GetProperty("id").GetString()!;
        await RequestAsync(HttpMethod.Put, $"{userPath}/{userId}", new { username = Key("user"), email = "two@example.invalid", tenantId = id });
        Require((await RequestAsync(HttpMethod.Get, $"{userPath}/{userId}")).GetProperty("email").GetString() == "two@example.invalid", "Wrong updated email.");
        Require((await RequestAsync(HttpMethod.Get, userPath)).EnumerateArray().Any(x => x.GetProperty("id").GetString() == userId), "User not listed.");
        var groupPath = "api/vertex/group";
        var group = await RequestAsync(HttpMethod.Post, groupPath, new { name = Key("group"), type = "team", tenantId = id });
        var groupId = group.GetProperty("id").GetString()!;
        Require((await RequestAsync(HttpMethod.Get, $"{groupPath}/{groupId}")).GetProperty("name").GetString() == Key("group"), "Wrong group.");
        Require((await RequestAsync(HttpMethod.Get, groupPath)).EnumerateArray().Any(x => x.GetProperty("id").GetString() == groupId), "Group missing.");
        await RequestAsync(HttpMethod.Post, $"{groupPath}/{groupId}/users/{userId}");
        await RequestAsync(HttpMethod.Delete, $"{groupPath}/{groupId}/users/{userId}");
        var authPath = "api/vertex/authorization";
        var auth = await RequestAsync(HttpMethod.Post, authPath, new { userId, groupId, resource = "process", permissions = "read" });
        var authId = auth.GetProperty("id").GetString()!;
        Require((await RequestAsync(HttpMethod.Get, authPath)).EnumerateArray().Any(x => x.GetProperty("id").GetString() == authId), "Authorization missing.");
        await RequestAsync(HttpMethod.Delete, $"{authPath}/{authId}");
        using var foreignClient = new HttpClient { BaseAddress = api.BaseAddress };
        foreignClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TokenFor("foreign", "ReadOnly"));
        using var foreign = await foreignClient.GetAsync($"{userPath}/{userId}");
        Require(foreign.StatusCode == HttpStatusCode.NotFound, "Foreign identity must be hidden.");
        await RequestAsync(HttpMethod.Get, "api/identity/list-tenants");
        await RequestAsync(HttpMethod.Get, "api/identity/validate-user?username=local", expected: HttpStatusCode.NotImplemented);
        Require((await RequestAsync(HttpMethod.Get, "api/identity/password-management")).GetProperty("mode").GetString() == "external-oidc", "Unexpected password manager.");
        await RequestAsync(HttpMethod.Delete, $"{userPath}/{userId}");
        await RequestAsync(HttpMethod.Get, $"{userPath}/{userId}", expected: HttpStatusCode.NotFound);
        await RequestAsync(HttpMethod.Delete, "api/tenant/" + id);
    }

    private async Task TenantlessIdentityAsync()
    {
        using var reader = new HttpClient { BaseAddress = api.BaseAddress };
        reader.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TokenFor("", "ReadOnly"));
        foreach (var path in new[] { "api/vertex/user", "api/vertex/group", "api/vertex/authorization", "api/tenant" })
        {
            using var denied = await reader.GetAsync(path);
            Require(denied.StatusCode == HttpStatusCode.Forbidden, $"Reader without a tenant received HTTP {(int)denied.StatusCode} from {path}.");
            Console.WriteLine($"HTTP GET /{path} missing-tenant={(int)denied.StatusCode}");
        }
    }

    private async Task<T> RpcAsync<T>(string name, Func<Metadata, AsyncUnaryCall<T>> operation)
    {
        try
        {
            using var denied = operation([]);
            await denied.ResponseAsync;
            throw new InvalidDataException($"Anonymous {name} unexpectedly succeeded.");
        }
        catch (RpcException error) when (error.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied)
        {
            using var call = operation(new Metadata { { "authorization", "Bearer " + token } });
            var result = await call.ResponseAsync;
            Console.WriteLine($"gRPC {name} authorized=OK anonymous={error.StatusCode}");
            return result;
        }
    }

    private async Task GrpcAsync()
    {
        using var channel = GrpcChannel.ForAddress(grpc);
        var v = new V.VertexBPMNService.VertexBPMNServiceClient(channel);
        var m = new M.VertexBPMNMCPService.VertexBPMNMCPServiceClient(channel);
        var key = Key("grpc");
        await RpcAsync("primary/RegisterCmmnModel", h => v.RegisterCmmnModelAsync(new V.RegisterCmmnRequest { CaseId = key, CmmnXml = Case(key) }, h));
        var first = (await RpcAsync("primary/ExecuteCase", h => v.ExecuteCaseAsync(new V.ExecuteCaseRequest { CaseId = key }, h))).CaseInstanceId;
        await RpcAsync("primary/TriggerUserEvent", h => v.TriggerUserEventAsync(new V.TriggerEventRequest { CaseId = first, EventId = "user-event" }, h));
        await RpcAsync("primary/UpdateCaseFileItem", h => v.UpdateCaseFileItemAsync(new V.CaseFileUpdateRequest { CaseId = first, CaseFileItemId = "item", NewValue = "changed" }, h));
        await RpcAsync("primary/GenerateAdHocSubprocess", h => v.GenerateAdHocSubprocessAsync(new V.GenerateAdHocSubprocessRequest { CaseId = first, PlanItemId = "optional-review" }, h));
        var second = (await RpcAsync("managed/ExecuteCase", h => m.ExecuteCaseAsync(new M.ExecuteCaseRequest { CaseId = key }, h))).CaseInstanceId;
        Require(first != second && Guid.TryParse(second, out _), "gRPC returned the same case twice.");
        await RpcAsync("managed/TriggerUserEvent", h => m.TriggerUserEventAsync(new M.TriggerEventRequest { CaseId = second, EventId = "user-event" }, h));
        await RpcAsync("managed/UpdateCaseFileItem", h => m.UpdateCaseFileItemAsync(new M.CaseFileUpdateRequest { CaseId = second, CaseFileItemId = "item", NewValue = "changed" }, h));
        await RpcAsync("managed/GenerateAdHocSubprocess", h => m.GenerateAdHocSubprocessAsync(new M.GenerateAdHocSubprocessRequest { CaseId = second, PlanItemId = "optional-review" }, h));
        var history = await RpcAsync("managed/GetHistoricalContext", h => m.GetHistoricalContextAsync(new M.HistoricalContextRequest { CaseId = second }, h));
        Require(history.HistoricalData.Count != 0 && history.HistoricalData.All(entry => entry.CaseId == second) &&
            history.HistoricalData.Any(entry => entry.CaseFile.TryGetValue("item", out var value) && value == "changed"),
            "Historical context did not contain the persisted case-file mutation for the second case.");
        var headers = new Metadata { { "authorization", "Bearer " + token } };
        using var invalid = v.ExecuteCaseAsync(new V.ExecuteCaseRequest(), headers, DateTime.UtcNow.AddSeconds(30));
        await ExpectRpcAsync("primary/ExecuteCase", invalid.ResponseAsync, StatusCode.InvalidArgument);
        using var missing = m.GetHistoricalContextAsync(new M.HistoricalContextRequest { CaseId = Guid.NewGuid().ToString() }, headers, DateTime.UtcNow.AddSeconds(30));
        await ExpectRpcAsync("managed/GetHistoricalContext", missing.ResponseAsync, StatusCode.NotFound);
    }

    private static async Task ExpectRpcAsync(string method, Task call, StatusCode status)
    {
        try { await call; }
        catch (RpcException error) when (error.StatusCode == status)
        {
            Console.WriteLine($"gRPC {method} invalid-input={status}");
            return;
        }
        throw new InvalidDataException($"{method} must return {status}.");
    }
}
