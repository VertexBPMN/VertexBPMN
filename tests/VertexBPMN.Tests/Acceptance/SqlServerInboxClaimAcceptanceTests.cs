using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VertexBPMN.Application;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Acceptance;

[Trait("Category", "SqlServerInboxAcceptance")]
public sealed class SqlServerInboxClaimAcceptanceTests
{
	// A caller's key can itself contain the index name echoed in SQL Server diagnostics.
	private const string ClaimKey = "'IX_RuntimeInbox_TenantScope_Operation_IdempotencyKey'";

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ConcurrentStartsOnTwoHostsReturnOneDurableResultPerTenant(bool uniqueConstraint)
	{
		var admin = Environment.GetEnvironmentVariable("VERTEXBPMN_TEST_SQLSERVER_ADMIN");
		Assert.SkipUnless(!string.IsNullOrWhiteSpace(admin), "An isolated SQL Server test instance must be configured.");
		var ct = TestContext.Current.CancellationToken;
		var connection = new SqlConnectionStringBuilder(admin)
		{
			InitialCatalog = $"VertexInboxTest_{Guid.NewGuid():N}",
			Pooling = false
		};
		Assert.Empty(connection.AttachDBFilename);
		var barrier = new ConcurrentStartClaims();
		var options = new DbContextOptionsBuilder<BpmnDbContext>()
			.UseVertexSqlServer(connection.ConnectionString)
			.AddInterceptors(barrier).Options;
		await using var database = new BpmnDbContext(options);
		try
		{
			await database.Database.MigrateAsync(ct);
			if (uniqueConstraint)
			{
				// SQL Server reports 2601 for a unique index and 2627 for a unique constraint.
				await database.Database.ExecuteSqlRawAsync("""
					DROP INDEX IX_RuntimeInbox_TenantScope_Operation_IdempotencyKey ON dbo.RuntimeInbox;
					ALTER TABLE dbo.RuntimeInbox ADD CONSTRAINT IX_RuntimeInbox_TenantScope_Operation_IdempotencyKey
					    UNIQUE (TenantScope, Operation, IdempotencyKey);
					""", ct);
			}

			var id = await StartOnSeparateHostsAsync(options, ct);
			Assert.Equal(2, barrier.Arrivals);
			await using var restarted = NewHost(options);
			using var client = restarted.CreateClient();
			Assert.Equal(id, await StartAsync(client, "tenant-a", ct));
			await DeployAsync(client, "tenant-b", ct);
			await AssertUnrelatedUniqueViolationAsync(restarted.Services, database, ct);
			var foreignId = await StartAsync(client, "tenant-b", ct);
			Assert.NotEqual(id, foreignId);
			await AssertOneEffectAsync(database, "tenant-a", id, ct);
			await AssertOneEffectAsync(database, "tenant-b", foreignId, ct);
			await AssertOtherTransitionsReplayAsync(restarted.Services, database, id, ct);
		}
		finally
		{
			// Only the randomly named database allocated above belongs to this test.
			using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
			await database.Database.EnsureDeletedAsync(cleanup.Token);
		}
	}

	private static CustomWebApplicationFactory NewHost(DbContextOptions<BpmnDbContext> options) =>
		new CustomWebApplicationFactory().WithTestServices(services =>
		{
			services.RemoveAll<DbContextOptions<BpmnDbContext>>();
			services.AddSingleton(options);
			var registry = new ServiceTaskRegistry();
			registry.Register("inbox:retry", new TransientHandler());
			services.AddSingleton<IServiceTaskRegistry>(registry);
		});

	private static async Task<Guid> StartOnSeparateHostsAsync(DbContextOptions<BpmnDbContext> options, CancellationToken ct)
	{
		await using var first = NewHost(options);
		await using var second = NewHost(options);
		using var firstClient = first.CreateClient();
		using var secondClient = second.CreateClient();
		await DeployAsync(firstClient, "tenant-a", ct);
		var ids = await Task.WhenAll(StartAsync(firstClient, "tenant-a", ct), StartAsync(secondClient, "tenant-a", ct));
		Assert.Equal(ids[0], ids[1]);
		return ids[0];
	}

	private static async Task DeployAsync(HttpClient client, string tenantId, CancellationToken ct)
	{
		const string bpmn = """
			<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:inbox">
			  <message id="reply" name="reply"/><signal id="released" name="released"/>
			  <process id="inbox" isExecutable="true">
			    <startEvent id="s"/><sequenceFlow id="f" sourceRef="s" targetRef="review"/>
			    <userTask id="review" name="Review"/><sequenceFlow id="g" sourceRef="review" targetRef="waitReply"/>
			    <intermediateCatchEvent id="waitReply"><messageEventDefinition messageRef="reply"/></intermediateCatchEvent>
			    <sequenceFlow id="h" sourceRef="waitReply" targetRef="waitRelease"/>
			    <intermediateCatchEvent id="waitRelease"><signalEventDefinition signalRef="released"/></intermediateCatchEvent>
			    <sequenceFlow id="i" sourceRef="waitRelease" targetRef="retry"/>
			    <serviceTask id="retry" implementation="inbox:retry"/><sequenceFlow id="j" sourceRef="retry" targetRef="end"/>
			    <endEvent id="end"/>
			  </process>
			</definitions>
			""";
		using var response = await client.PostAsJsonAsync("/api/repository", new { bpmnXml = bpmn, name = "inbox", tenantId }, ct);
		response.EnsureSuccessStatusCode();
	}

	private static async Task AssertUnrelatedUniqueViolationAsync(IServiceProvider services, BpmnDbContext db, CancellationToken ct)
	{
		await db.Database.ExecuteSqlRawAsync("CREATE UNIQUE INDEX IX_Test_OtherKey ON dbo.RuntimeInbox(IdempotencyKey)", ct);
		await using var scope = services.CreateAsyncScope();
		var runtime = scope.ServiceProvider.GetRequiredService<IProcessExecutionRuntime>();
		var definition = await db.ProcessDefinitions.AsNoTracking().SingleAsync(d => d.TenantId == "tenant-b", ct);
		var error = await Assert.ThrowsAsync<DbUpdateException>(() =>
			runtime.StartAsync(definition, null, null, "tenant-b", ClaimKey, ct).AsTask());
		var sql = Assert.IsType<SqlException>(error.InnerException);
		Assert.Equal(2601, sql.Number);
		Assert.Contains("IX_Test_OtherKey", sql.Message, StringComparison.Ordinal);
		await db.Database.ExecuteSqlRawAsync("DROP INDEX IX_Test_OtherKey ON dbo.RuntimeInbox", ct);
	}

	private static async Task AssertOtherTransitionsReplayAsync(IServiceProvider services, BpmnDbContext db, Guid id, CancellationToken ct)
	{
		await using var scope = services.CreateAsyncScope();
		var runtime = scope.ServiceProvider.GetRequiredService<IProcessExecutionRuntime>();
		const string tenant = "tenant-a";
		var taskId = await db.Tasks.Where(t => t.ProcessInstanceId == id).Select(t => t.Id).SingleAsync(ct);
		await runtime.CompleteUserTaskAsync(taskId, null, ClaimKey, ct);
		await runtime.CompleteUserTaskAsync(taskId, null, ClaimKey, ct);
		var reply = await runtime.CorrelateMessageAsync("reply", id, null, tenant, ClaimKey, ct);
		Assert.Equal("correlated", reply.ResultType);
		Assert.Equal(reply, await runtime.CorrelateMessageAsync("reply", id, null, tenant, ClaimKey, ct));
		await runtime.BroadcastSignalAsync("released", null, tenant, ClaimKey, ct);
		await runtime.BroadcastSignalAsync("released", null, tenant, ClaimKey, ct);
		var incident = await db.Incidents.Where(i => i.ProcessInstanceId == id).Select(i => i.Id).SingleAsync(ct);
		await runtime.RecoverIncidentAsync(incident, tenant, ClaimKey, ct);
		await runtime.RecoverIncidentAsync(incident, tenant, ClaimKey, ct);

		Assert.Equal("Completed", await db.ProcessInstances.Where(i => i.Id == id).Select(i => i.State).SingleAsync(ct));
		var effects = await db.RuntimeOutbox.Where(m => m.ProcessInstanceId == id).Select(m => m.EventType).ToListAsync(ct);
		foreach (var type in new[] { "UserTaskCompleted", "MessageCorrelated", "SignalCorrelated", "IncidentRecovered" })
		{
			Assert.Single(effects, effect => effect == type);
		}
		Assert.Equal(5, await db.RuntimeInbox.CountAsync(i => i.TenantId == tenant && i.IdempotencyKey == ClaimKey && i.CompletedAt != null, ct));
	}

	private sealed class TransientHandler : IServiceTaskHandler
	{
		private int _attempts;

		public Task ExecuteAsync(IDictionary<string, string> attributes, IDictionary<string, object> variables, CancellationToken ct = default) =>
			Interlocked.Increment(ref _attempts) == 1 ? throw new HttpRequestException("Transient service failure.") : Task.CompletedTask;
	}

	private static async Task<Guid> StartAsync(HttpClient client, string tenantId, CancellationToken ct)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, "/api/runtime/start")
		{
			Content = JsonContent.Create(new { processDefinitionKey = "inbox", tenantId })
		};
		request.Headers.Add("Idempotency-Key", ClaimKey);
		using var response = await client.SendAsync(request, ct);
		response.EnsureSuccessStatusCode();
		var instance = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
		return instance.GetProperty("id").GetGuid();
	}

	private static async Task AssertOneEffectAsync(BpmnDbContext db, string tenant, Guid id, CancellationToken ct)
	{
		Assert.Equal(id, await db.ProcessInstances.Where(i => i.TenantId == tenant).Select(i => i.Id).SingleAsync(ct));
		var inbox = await db.RuntimeInbox.AsNoTracking().SingleAsync(i => i.TenantId == tenant && i.Operation == "start", ct);
		Assert.Equal(ClaimKey, inbox.IdempotencyKey);
		Assert.Equal(id.ToString(), inbox.Result);
		Assert.NotNull(inbox.CompletedAt);
		Assert.Equal("review", await db.Tasks.Where(t => t.ProcessInstanceId == id).Select(t => t.ActivityId).SingleAsync(ct));
		Assert.Equal(id, await db.RuntimeOutbox.Where(m => m.TenantId == tenant && m.EventType == "ProcessStarted")
			.Select(m => m.ProcessInstanceId).SingleAsync(ct));
	}

	private sealed class ConcurrentStartClaims : SaveChangesInterceptor
	{
		private readonly TaskCompletionSource _both = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private int _arrivals;
		public int Arrivals => _arrivals;

		public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
			InterceptionResult<int> result, CancellationToken cancellationToken = default)
		{
			if (eventData.Context!.ChangeTracker.Entries<RuntimeInboxMessage>().Any(e => e.State == EntityState.Added
				&& e.Entity.TenantId == "tenant-a" && e.Entity.IdempotencyKey == ClaimKey))
			{
				if (Interlocked.Increment(ref _arrivals) == 2)
				{
					_both.TrySetResult();
				}

				await _both.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
			}

			return result;
		}
	}
}
