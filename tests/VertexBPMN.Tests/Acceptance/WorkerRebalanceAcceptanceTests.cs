using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Domain.Model.Bpmn;
using VertexBPMN.Engine.Execution;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Acceptance;

[Collection("IntegratedApi")]
public sealed class WorkerRebalanceAcceptanceTests
{
    [Fact]
    public async Task TwoHostsAssignOnlyMovableTokensWithinCapacityAndRestartKeepsTheirOwners()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = new SqliteConnection($"Data Source=worker-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False");
        await using var registry = new SqliteConnection($"Data Source=registry-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False");
        await database.OpenAsync(ct);
        await registry.OpenAsync(ct);
        var registryOptions = new DbContextOptionsBuilder<DependencyRegistryDbContext>().UseSqlite(registry.ConnectionString).Options;
        var instanceId = Guid.NewGuid();
        var protectedId = Guid.NewGuid();
        var heldId = Guid.NewGuid();
        var staleId = Guid.NewGuid();
        await using (var firstHost = Host(database, registryOptions))
        await using (var secondHost = Host(database, registryOptions))
        {
            using var first = firstHost.CreateClient();
            using var second = secondHost.CreateClient();
            await RegisterWorkersAsync(first, second, ct);
            await SeedAsync(firstHost, instanceId, protectedId, heldId, staleId, ct);
            var counts = await Task.WhenAll(RebalanceAsync(first, ct), RebalanceAsync(second, ct));
            Assert.Equal(2, counts.Sum());
        }

        await using var restarted = Host(database, registryOptions);
        using var client = restarted.CreateClient();
        Assert.Equal(0, await RebalanceAsync(client, ct));
        await using var scope = restarted.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
        var stored = await db.ExecutionTokens.AsNoTracking().Where(token => token.ProcessInstanceId == instanceId).ToListAsync(ct);
        AssertAssignments(stored, protectedId, heldId, staleId);
        var externalLease = await db.ExternalTaskJobs.AsNoTracking().SingleAsync(job => job.ProcessInstanceId == instanceId, ct);
        Assert.Equal(ExternalTaskState.Leased, externalLease.State);
        Assert.Equal("lease-worker", externalLease.WorkerSubject);
        Assert.Equal("lease-worker", stored.Single(token => token.Id == externalLease.WaitTokenId).AssignedWorker);
        await AssertSingleBusinessDispatchAsync(database, registryOptions, scope.ServiceProvider, staleId, instanceId, ct);
    }

    private static async Task RegisterWorkersAsync(HttpClient first, HttpClient second, CancellationToken ct)
    {
        await RegisterAsync(first, "alpha", "serviceTask", 2, ct);
        await RegisterAsync(second, "beta", "serviceTask", 1, ct);
        await RegisterAsync(second, "full", "serviceTask", 1, ct);
        await RegisterAsync(first, "other", "anotherType", 9, ct);
        using var heartbeat = await first.PostAsJsonAsync("/api/load-balancer/workers/full/heartbeat", new WorkerHeartbeatRequest(1), ct);
        heartbeat.EnsureSuccessStatusCode();
        var known = await first.GetFromJsonAsync<List<WorkerNode>>("/api/load-balancer/workers", ct);
        Assert.Equal(4, known!.Count);
    }

    private static void AssertAssignments(List<ExecutionToken> stored, Guid protectedId, Guid heldId, Guid staleId)
    {
        Assert.Equal("offline", stored.Single(token => token.Id == protectedId).AssignedWorker);
        Assert.Equal("alpha", stored.Single(token => token.Id == heldId).AssignedWorker);
        Assert.True(stored.Single(token => token.Id == staleId).AssignedWorker is "alpha" or "beta");
        Assert.Equal(2, stored.Count(token => token.AssignedWorker == "alpha"));
        Assert.Single(stored, token => token.AssignedWorker == "beta");
        Assert.DoesNotContain(stored, token => token.AssignedWorker is "full" or "other");
        Assert.DoesNotContain(stored, token => token.NodeType == "unsupported" && token.AssignedWorker != null);
    }

    private static async Task AssertSingleBusinessDispatchAsync(SqliteConnection database, DbContextOptions<DependencyRegistryDbContext> registryOptions,
        IServiceProvider first, Guid tokenId, Guid instanceId, CancellationToken ct)
    {
        await using var otherHost = Host(database, registryOptions);
        using var anotherClient = otherHost.CreateClient();
        await using var contender = otherHost.Services.CreateAsyncScope();
        var firstDelivery = await first.GetRequiredService<IProcessInstanceStore>().GetTokenAsync(tokenId);
        var replayedDelivery = await contender.ServiceProvider.GetRequiredService<IProcessInstanceStore>().GetTokenAsync(tokenId);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var processed = Task.WhenAll(DispatchAsync(first, firstDelivery, start.Task, ct),
            DispatchAsync(contender.ServiceProvider, replayedDelivery, start.Task, ct));
        start.SetResult();
        await processed;
        var db = first.GetRequiredService<BpmnDbContext>();
        Assert.Equal(ExecutionToken.CompletedState, await db.ExecutionTokens.AsNoTracking().Where(token => token.Id == tokenId)
            .Select(token => token.State).SingleAsync(ct));
        Assert.Single(await db.RuntimeOutbox.AsNoTracking().Where(item => item.ProcessInstanceId == instanceId
            && item.EventType == "ServiceTaskDispatch").ToListAsync(ct));
    }

    private static async Task DispatchAsync(IServiceProvider services, ExecutionToken token, Task start, CancellationToken ct)
    {
        var engine = services.GetRequiredService<DistributedProcessEngine>();
        var model = new BpmnModel("rebalance", "Worker assignment", Events: [], Gateways: [], Subprocesses: [], SequenceFlows: [],
            Tasks: [new BpmnTask(token.CurrentNodeId, "serviceTask", Implementation: "ship-confirmation")]);
        var processToken = typeof(DistributedProcessEngine).GetMethod("ProcessTokenAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(processToken);
        await start.WaitAsync(ct);
        await Assert.IsAssignableFrom<Task>(processToken.Invoke(engine, [token, model, new List<string>(), null, ct]));
    }

    private static CustomWebApplicationFactory Host(SqliteConnection database, DbContextOptions<DependencyRegistryDbContext> registry)
        => new CustomWebApplicationFactory().WithPersistentBpmnDatabase(database.ConnectionString).WithTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<DependencyRegistryDbContext>>();
            services.AddSingleton(registry);
        });

    private static async Task RegisterAsync(HttpClient client, string id, string type, int capacity, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync("/api/load-balancer/workers",
            new WorkerRegistrationRequest(id, "localhost", 5001, [type], capacity), ct);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<int> RebalanceAsync(HttpClient client, CancellationToken ct)
    {
        using var response = await client.PostAsync("/api/load-balancer/rebalance", null, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("rebalancedTokens").GetInt32();
    }

    private static async Task SeedAsync(CustomWebApplicationFactory host, Guid instanceId, Guid protectedId, Guid heldId, Guid staleId,
        CancellationToken ct)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
        var definition = new ProcessDefinition
        {
            Id = Guid.NewGuid(), Key = "rebalance", Name = "Worker assignment", Version = 1,
            Deployment = new EngineDeployment { Id = Guid.NewGuid(), Name = "rebalance" }
        };
        db.ProcessDefinitions.Add(definition);
        db.ProcessInstances.Add(new ProcessInstance { Id = instanceId, ProcessDefinitionId = definition.Id, ProcessId = definition.Key });
        var now = DateTime.UtcNow;
        db.ExecutionTokens.Add(new ExecutionToken(protectedId, instanceId, "leased", "serviceTask") { AssignedWorker = "offline", AssignedAt = now });
        db.ExecutionTokens.Add(new ExecutionToken(heldId, instanceId, "held", "serviceTask") { AssignedWorker = "alpha", AssignedAt = now.AddHours(-1) });
        db.ExecutionTokens.Add(new ExecutionToken(staleId, instanceId, "stale", "serviceTask") { AssignedWorker = "offline", AssignedAt = now.AddHours(-1) });
        db.ExecutionTokens.Add(new ExecutionToken(Guid.NewGuid(), instanceId, "unassigned", "serviceTask"));
        var wait = new ExecutionToken(Guid.NewGuid(), instanceId, "external", "serviceTask")
        {
            ActivityExecutionId = Guid.NewGuid(), ScopeExecutionId = instanceId, State = ExecutionToken.WaitingState,
            AssignedWorker = "lease-worker", AssignedAt = now.AddHours(-1)
        };
        db.ExecutionTokens.Add(wait);
        var epoch = new DateTimeOffset(now).ToUnixTimeMilliseconds();
        db.ExternalTaskJobs.Add(new ExternalTaskJob
        {
            Id = Guid.NewGuid(), TenantId = "tenant", ProcessInstanceId = instanceId, DefinitionId = definition.Id, DefinitionVersion = 1,
            ActivityId = wait.CurrentNodeId, ActivityExecutionId = wait.ActivityExecutionId.Value, WaitTokenId = wait.Id, ScopeExecutionId = instanceId,
            Topic = "processing", ContractVersion = "1", State = ExternalTaskState.Leased, MaxAttempts = 2, AttemptsStarted = 1,
            CreatedAt = epoch, AvailableAt = epoch, Deadline = epoch + 600_000, LeaseExpiresAt = epoch + 300_000,
            LeaseId = Guid.NewGuid(), LeaseGeneration = 1, WorkerIssuer = "issuer", WorkerSubject = "lease-worker"
        });
        for (var i = 0; i < 70; i++)
        {
            db.ExecutionTokens.Add(new ExecutionToken(Guid.NewGuid(), instanceId, "other", "unsupported"));
        }
        await db.SaveChangesAsync(ct);
    }
}
