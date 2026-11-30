using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VertexBPMN.Application.Handlers;
using VertexBPMN.Domain.Exceptions;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Integration.Handlers;

public sealed class TenantContextEnrichmentTests
{
    private const string LookupModel = """
        <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:z="http://zeebe.io/schema/zeebe/1.0" targetNamespace="urn:context">
          <process id="lookup" isExecutable="true"><startEvent id="s"/><sequenceFlow id="a" sourceRef="s" targetRef="lookupData"/>
            <serviceTask id="lookupData"><extensionElements><z:taskDefinition type="contextEnrichment"/><z:taskHeaders>
              <z:header key="context:sourceType" value="database"/><z:header key="context:query" value="definition:lookup"/>
              <z:header key="context:transform" value="{label: data.name}"/><z:header key="context:resultVariable" value="info"/>
              <z:header key="context:cacheKey" value="same"/><z:header key="context:cacheTtl" value="3600"/>
            </z:taskHeaders></extensionElements></serviceTask><sequenceFlow id="b" sourceRef="lookupData" targetRef="e"/><endEvent id="e"/>
          </process></definitions>
        """;

    [Fact]
    public async Task PersistentBpmnResolvesOnlyTheRuntimeTenantAndCachesSeparateSnapshots()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new CustomWebApplicationFactory();
        using var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
        var ids = new List<Guid>();
        foreach (var tenant in new[] { "tenant-a", "tenant-b" })
        {
            await DeployAsync(client, db, tenant, ct);
            using var started = await client.PostAsJsonAsync("/api/runtime/start", new
            {
                processDefinitionKey = "lookup", tenantId = tenant,
                variables = new Dictionary<string, object>(StringComparer.Ordinal) { ["tenantId"] = "forged" }
            }, ct);
            started.EnsureSuccessStatusCode();
            var id = (await started.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();
            var instance = await db.ProcessInstances.AsNoTracking().SingleAsync(i => i.Id == id, ct);
            Assert.Equal("Completed", instance.State);
            Assert.Equal(tenant, JsonSerializer.SerializeToElement(instance.Variables["info"]).GetProperty("label").GetString());
            ids.Add(id);
        }
        var handler = scope.ServiceProvider.GetRequiredService<ContextEnrichmentServiceTaskHandler>();
        var variables = new Dictionary<string, object>(StringComparer.Ordinal);
        var cache = Config("cache");
        cache["context:cacheKey"] = "same";
        foreach (var tenant in new[] { "tenant-a", "tenant-b" })
        {
            await handler.ExecuteAsync(tenant, cache, variables, ct);
            Assert.Equal(tenant, Value(variables).GetProperty("name").GetString());
        }
        var foreign = Config("db");
        foreign["context:query"] = $"instance:{ids[1]}";
        await Assert.ThrowsAsync<ServiceTaskExecutionException>(() => handler.ExecuteAsync("tenant-a", foreign, variables, ct));
        await Assert.ThrowsAsync<ServiceTaskExecutionException>(() => handler.ExecuteAsync(cache, variables, ct));
    }

    [Fact]
    public async Task CompositeReadsChangedDataAndCachedVersionAndValidatesExpressions()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new CustomWebApplicationFactory();
        using var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
        await DeployAsync(client, db, "tenant-a", ct);
        var handler = scope.ServiceProvider.GetRequiredService<ContextEnrichmentServiceTaskHandler>();
        var variables = new Dictionary<string, object>(StringComparer.Ordinal) { ["out"] = JsonSerializer.SerializeToElement(new { keep = true }) };
        var config = Config("db");
        config["context:query"] = "definition:lookup";
        config["context:cacheKey"] = "snapshot";
        config["context:cacheTtl"] = "3600";
        config["context:mergeStrategy"] = "merge";
        await handler.ExecuteAsync("tenant-a", config, variables, ct);
        Assert.True(Value(variables).GetProperty("keep").GetBoolean());
        await db.ProcessDefinitions.Where(d => d.Key == "lookup").ExecuteUpdateAsync(x => x.SetProperty(d => d.Name, "changed"), ct);
        config["context:sourceType"] = "composite";
        config["context:transform"] = "{current: data.database.name, previous: data.cache.name}";
        config["context:mergeStrategy"] = "flatten";
        await handler.ExecuteAsync("tenant-a", config, variables, ct);
        Assert.Equal("changed", variables["context_current"]);
        Assert.Equal("tenant-a", variables["context_previous"]);
        config["context:filter"] = "$.database";
        config["context:transform"] = "data.name";
        config["context:mergeStrategy"] = "replace";
        await handler.ExecuteAsync("tenant-a", config, variables, ct);
        Assert.Equal("changed", variables["out"]);
        config["context:transform"] = "{broken:";
        await Assert.ThrowsAsync<ServiceTaskExecutionException>(() => handler.ExecuteAsync("tenant-a", config, variables, ct));
        var missing = Config("cache");
        missing["context:cacheKey"] = "absent";
        missing["context:failOnError"] = "false";
        await handler.ExecuteAsync("tenant-a", missing, variables, ct);
        Assert.Contains("not found", Value(variables).GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CacheEntryExpiresAndCompositeReportsMissingSources()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var factory = new CustomWebApplicationFactory();
        using var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
        await DeployAsync(client, db, "tenant-a", ct);
        var handler = scope.ServiceProvider.GetRequiredService<ContextEnrichmentServiceTaskHandler>();
        var variables = new Dictionary<string, object>(StringComparer.Ordinal);
        var settings = Config("database");
        settings["context:query"] = "definition:lookup";
        settings["context:cacheKey"] = "brief";
        settings["context:cacheTtl"] = "1";
        await handler.ExecuteAsync("tenant-a", settings, variables, ct);
        settings["context:sourceType"] = "cache";
        await handler.ExecuteAsync("tenant-a", settings, variables, ct);
        await Task.Delay(TimeSpan.FromMilliseconds(1100), ct);
        await Assert.ThrowsAsync<ServiceTaskExecutionException>(() => handler.ExecuteAsync("tenant-a", settings, variables, ct));
        settings["context:sourceType"] = "composite";
        settings["context:failOnError"] = "false";
        await handler.ExecuteAsync("tenant-a", settings, variables, ct);
        Assert.Equal("tenant-a", Value(variables).GetProperty("database").GetProperty("name").GetString());
        Assert.True(Value(variables).GetProperty("errors").TryGetProperty("cache", out _));
    }

    private static Dictionary<string, string> Config(string source) => new(StringComparer.Ordinal)
    {
        ["context:sourceType"] = source, ["context:resultVariable"] = "out"
    };

    private static JsonElement Value(Dictionary<string, object> variables) => JsonSerializer.SerializeToElement(variables["out"]);

    private static async Task DeployAsync(HttpClient client, BpmnDbContext db, string tenant, CancellationToken ct)
    {
        using var deployed = await client.PostAsJsonAsync("/api/repository", new { bpmnXml = LookupModel, name = "lookup", tenantId = tenant }, ct);
        deployed.EnsureSuccessStatusCode();
        await db.ProcessDefinitions.Where(d => d.Key == "lookup" && d.TenantId == tenant)
            .ExecuteUpdateAsync(update => update.SetProperty(d => d.Name, tenant), ct);
    }
}
