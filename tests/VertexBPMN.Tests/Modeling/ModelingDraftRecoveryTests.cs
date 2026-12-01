using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Engine.Modeling;

namespace VertexBPMN.Tests.Modeling;

public sealed class ModelingDraftRecoveryTests
{
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task MutatingReturnedDraftCannotGrantApproval()
	{
		await using var host = await ModelingDraftTestHost.CreateAsync();
		await host.EnableAsync();
		var caller = ModelingDraftTestHost.Actor();
		var draft = await host.Drafts.CreateAsync(caller, "Rechnung prüfen", Token);
		draft.State = ProcessModelDraftState.Approved;
		draft.ApprovedBy = "other";
		var error = await Assert.ThrowsAsync<ModelingRequestException>(() => host.Drafts.DeployAsync(caller, draft.Id, 1, Token));
		Assert.Equal("MODEL-STATE", error.Code);
		Assert.Equal(ProcessModelDraftState.Draft, (await host.Drafts.GetAsync(caller, draft.Id, Token)).State);
		Assert.False(await host.Engine.ProcessDefinitions.AnyAsync(Token));
	}

	[Fact]
	public async Task WorkerReportsAnUnavailableStoreAndStopsOnCancellation()
	{
		await using var host = await ModelingDraftTestHost.CreateAsync();
		await host.CloseEngineStoreAsync();
		using var logs = new CaptureLogs();
		using var factory = LoggerFactory.Create(builder => builder.AddProvider(logs));
		using var worker = new ModelingAuditWorker(host.Delivery, factory.CreateLogger<ModelingAuditWorker>());
		await worker.StartAsync(Token);
		try
		{
			await logs.RetryLogged.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
		}
		finally
		{
			await worker.StopAsync(Token);
		}
		Assert.True(worker.ExecuteTask!.IsCompleted);
	}

	[Fact]
	public async Task ConcurrentQuotaReservationsPreserveBothCommittedRequests()
	{
		await using var host = await ModelingDraftTestHost.CreateAsync();
		const string tenant = "tenant-a";
		var clock = new TestClock();
		// Commit a competing reservation after the first read and before the insert.
		void ReserveFirst(object? sender, SavingChangesEventArgs args)
		{
			host.Engine.SavingChanges -= ReserveFirst;
			host.Engine.Database.ExecuteSql(
				$"INSERT INTO ModelingGenerationQuotas (TenantId, RequestTicksJson, Revision) VALUES ({tenant}, {JsonSerializer.Serialize(new[] { clock.UtcNow.UtcTicks })}, {1})");
		}
		host.Engine.SavingChanges += ReserveFirst;
		await GenerationQuotaStore.ReserveAsync(host.Engine, tenant, 3, clock, Token);
		// The tracked row still has revision 2 when another writer changes revision 3.
		await host.Engine.ModelingGenerationQuotas.ExecuteUpdateAsync(
			update => update.SetProperty(q => q.Revision, q => q.Revision + 1), Token);
		await GenerationQuotaStore.ReserveAsync(host.Engine, tenant, 3, clock, Token);
		var row = await host.Engine.ModelingGenerationQuotas.AsNoTracking().SingleAsync(Token);
		Assert.Equal(4, row.Revision);
		Assert.Equal(3, JsonSerializer.Deserialize<List<long>>(row.RequestTicksJson)!.Count);
	}

	[Fact]
	public async Task ReplaysPendingAuditAndDeduplicatesAfterCentralCommit()
	{
		await using var host = await ModelingDraftTestHost.CreateAsync();
		await host.EnableAsync();
		ModelingAuditRecord pending;
		// Occupying the central connection forces the separate delivery transaction to fail.
		await using (var occupied = await host.Audit.Database.BeginTransactionAsync(Token))
		{
			await host.Drafts.CreateAsync(ModelingDraftTestHost.Actor(), "Rechnung prüfen", Token);
			pending = await host.Engine.ModelingAuditRecords.AsNoTracking().SingleAsync(Token);
			Assert.Empty(await host.Audit.AuditLogs.ToArrayAsync(Token));
			await occupied.RollbackAsync(Token);
		}
		await host.Delivery.DrainAsync(Token);
		Assert.Single(await host.Audit.AuditLogs.ToArrayAsync(Token));
		Assert.Empty(await host.Engine.ModelingAuditRecords.ToArrayAsync(Token));

		// Recreate the state after a central commit but before the source row is removed.
		host.Engine.ChangeTracker.Clear();
		host.Engine.ModelingAuditRecords.Add(pending);
		await host.Engine.SaveChangesAsync(Token);
		using var worker = new ModelingAuditWorker(host.Delivery, NullLogger<ModelingAuditWorker>.Instance);
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
		deadline.CancelAfter(TimeSpan.FromSeconds(10));
		await worker.StartAsync(Token);
		try
		{
			while (await host.Engine.ModelingAuditRecords.AnyAsync(deadline.Token))
			{
				await Task.Delay(TimeSpan.FromMilliseconds(20), deadline.Token);
			}
		}
		finally
		{
			await worker.StopAsync(Token);
		}
		await host.Delivery.DeliverAsync(pending.Id, Token);
		Assert.Single(await host.Audit.AuditLogs.ToArrayAsync(Token));
		Assert.Empty(await host.Engine.ModelingAuditRecords.ToArrayAsync(Token));
	}

	[Fact]
	public async Task ReleasesQuotaAtTheRollingHourBoundary()
	{
		var clock = new TestClock();
		await using var host = await ModelingDraftTestHost.CreateAsync(clock: clock);
		await GenerationQuotaStore.ReserveAsync(host.Engine, "tenant-a", 1, clock, Token);
		clock.UtcNow += TimeSpan.FromMinutes(59);
		var limited = await Assert.ThrowsAsync<ModelingRequestException>(() =>
			GenerationQuotaStore.ReserveAsync(host.Engine, "tenant-a", 1, clock, Token));
		Assert.Equal(429, limited.StatusCode);
		clock.UtcNow += TimeSpan.FromMinutes(1);
		await GenerationQuotaStore.ReserveAsync(host.Engine, "tenant-a", 1, clock, Token);
		var quota = await host.Engine.ModelingGenerationQuotas.SingleAsync(Token);
		Assert.Equal([clock.UtcNow.UtcTicks], JsonSerializer.Deserialize<long[]>(quota.RequestTicksJson)!);
	}

	[Fact]
	public async Task InvalidModelRemainsInspectableAndErrorsAreRedacted()
	{
		const string canary = "synthetic-private-input-387";
		using var logs = new CaptureLogs();
		await using var host = await ModelingDraftTestHost.CreateAsync(response: "<" + canary, logs: logs);
		await host.EnableAsync();
		var author = ModelingDraftTestHost.Actor();
		var draft = await host.Drafts.CreateAsync(author, canary, Token);
		Assert.Null(draft.Xml);
		var diagnostics = await host.Drafts.ValidateAsync(author, draft.Id, Token);
		Assert.NotEmpty(diagnostics);
		var error = await Assert.ThrowsAsync<ModelingRequestException>(() =>
			host.Drafts.RequestApprovalAsync(author, draft.Id, 1, Token));
		Assert.Equal("MODEL-BLOCKING-DIAGNOSTICS", error.Code);
		var entry = await host.Audit.AuditLogs.SingleAsync(Token);
		Assert.Contains("Invalid", entry.DetailsJson, StringComparison.Ordinal);
		Assert.Contains(logs.Messages, message => message.Contains(ProcessDraftGenerator.PromptVersion, StringComparison.Ordinal));
		var messages = logs.Messages.Append(entry.DetailsJson!).Append(JsonSerializer.Serialize(diagnostics)).Append(error.Message);
		Assert.All(messages.Select(message => message.Contains(canary, StringComparison.Ordinal)), Assert.False);
	}

	[Fact]
	public async Task SingleApproverPolicyStillRequiresExplicitApproval()
	{
		await using var host = await ModelingDraftTestHost.CreateAsync(separateApprover: false);
		await host.EnableAsync();
		var author = ModelingDraftTestHost.Actor();
		var draft = await host.Drafts.CreateAsync(author, "Rechnung prüfen", Token);
		await host.Drafts.RequestApprovalAsync(author, draft.Id, 1, Token);
		await Assert.ThrowsAsync<ModelingRequestException>(() => host.Drafts.DeployAsync(author, draft.Id, 2, Token));
		var approved = await host.Drafts.ApproveAsync(author, draft.Id, 2, Token);
		Assert.Equal(ProcessModelDraftState.Approved, approved.State);
		Assert.Equal(approved.CreatedBy, approved.ApprovedBy);
	}

	[Fact]
	public async Task InvalidPrincipalsCannotReadDrafts()
	{
		await using var host = await ModelingDraftTestHost.CreateAsync();
		await host.EnableAsync();
		foreach (var (caller, status) in new[]
		{
			(new ClaimsPrincipal(new ClaimsIdentity()), 401),
			(ModelingDraftTestHost.Actor(tenant: ""), 403),
			(ModelingDraftTestHost.Actor(tenant: "tenant-a "), 403),
			(ModelingDraftTestHost.Actor(user: ""), 403),
			(ModelingDraftTestHost.Actor(role: "Guest"), 403)
		})
		{
			var error = await Assert.ThrowsAsync<ModelingRequestException>(() => host.Drafts.GetAsync(caller, Guid.NewGuid(), Token));
			Assert.Equal(status, error.StatusCode);
		}
	}

	private sealed class TestClock : TimeProvider
	{
		internal DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UnixEpoch;
		public override DateTimeOffset GetUtcNow() => UtcNow;
	}

	private sealed class CaptureLogs : ILoggerProvider, ILogger
	{
		internal List<string> Messages { get; } = [];
		internal TaskCompletionSource RetryLogged { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public ILogger CreateLogger(string categoryName) => this;
		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
		public bool IsEnabled(LogLevel logLevel) => true;
		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
		{
			Messages.Add(formatter(state, exception) + exception?.Message);
			if (eventId.Id == 4012)
			{
				RetryLogged.TrySetResult();
			}
		}
		public void Dispose() { }
	}
}
