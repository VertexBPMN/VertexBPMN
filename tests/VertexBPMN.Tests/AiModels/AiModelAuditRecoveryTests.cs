using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Infrastructure.Persistence.Services;

namespace VertexBPMN.Tests.AiModels;

public sealed class AiModelAuditRecoveryTests : IAsyncLifetime
{
	private const string Tenant = "audit-tenant";
	private const string Subject = "administrator";
	private const string Settings = "ai-model.settings.updated";
	private readonly SqliteConnection _engine = new("Data Source=:memory:");
	private readonly SqliteConnection _central = new("Data Source=:memory:");
	private readonly ServiceProvider _provider;
	private readonly AsyncServiceScope _request;
	private static CancellationToken Token => TestContext.Current.CancellationToken;
	private BpmnDbContext Source => _request.ServiceProvider.GetRequiredService<BpmnDbContext>();
	private ProcessMiningEventDbContext Central => _request.ServiceProvider.GetRequiredService<ProcessMiningEventDbContext>();
	private AiModelAuditDelivery Delivery => _provider.GetRequiredService<AiModelAuditDelivery>();

	public AiModelAuditRecoveryTests()
	{
		var services = new ServiceCollection();
		services.AddDbContext<BpmnDbContext>(options => options.UseSqlite(_engine));
		services.AddDbContext<ProcessMiningEventDbContext>(options => options.UseSqlite(_central));
		services.AddScoped<IAuditLogService, AuditLogService>();
		services.AddSingleton(TimeProvider.System);
		services.AddLogging();
		services.AddSingleton<AiModelAuditDelivery>();
		_provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
		_request = _provider.CreateAsyncScope();
	}

	public async ValueTask InitializeAsync()
	{
		await _engine.OpenAsync(Token);
		await _central.OpenAsync(Token);
		await Source.Database.EnsureCreatedAsync(Token);
		await Central.Database.EnsureCreatedAsync(Token);
	}

	public async ValueTask DisposeAsync()
	{
		await _request.DisposeAsync();
		await _provider.DisposeAsync();
		await _central.DisposeAsync();
		await _engine.DisposeAsync();
	}

	[Fact]
	public async Task CentralFailureLeavesCommittedEventForRetryEvenWhenRegistryFlagIsOffAsync()
	{
		Source.AiTenantSettings.Add(new AiTenantSettings { TenantId = Tenant, LocalOnly = true });
		var id = Delivery.Stage(Source, Tenant, Subject, Settings, "settings");
		await Source.SaveChangesAsync(Token);
		await using (var occupied = await Central.Database.BeginTransactionAsync(Token))
		{
			await Delivery.DeliverAsync(id, Token);
			Assert.True(await Source.AiModelAuditRecords.AnyAsync(row => row.Id == id && row.TenantId == Tenant, Token));
			Assert.Empty(await Central.AuditLogs.AsNoTracking().ToArrayAsync(Token));
			await occupied.RollbackAsync(Token);
		}
		Assert.False(await Source.FeatureFlags.AnyAsync(f => f.Name == "ai-models" && f.Enabled, Token));
		await Delivery.DrainAsync(Token);
		Assert.Empty(await Source.AiModelAuditRecords.AsNoTracking().ToArrayAsync(Token));
		Assert.True(await new AiModelQueries(Source, Tenant).Settings.AnyAsync(s => s.LocalOnly, Token));
		var entry = Assert.Single(await Central.AuditLogs.AsNoTracking().ToArrayAsync(Token));
		Assert.Equal((AiModelAuditDelivery.Resource, "settings", Settings, Tenant, Subject, $"ai-model-{id:N}"),
			(entry.Resource, entry.ResourceId, entry.Action, entry.TenantId, entry.UserId, entry.CorrelationId));
		Assert.Null(entry.DetailsJson);
	}

	[Fact]
	public async Task RecoveryAfterCentralCommitAcknowledgesSourceWithoutPublishingAgainAsync()
	{
		var first = Delivery.Stage(Source, Tenant, Subject, "ai-model.binding.consented", AiModelFeatures.Generate);
		var second = Delivery.Stage(Source, Tenant, Subject, "ai-model.binding.revoked", AiModelFeatures.Generate);
		await Source.SaveChangesAsync(Token);
		await Source.Database.ExecuteSqlRawAsync("""
			CREATE TRIGGER FailRegistryAcknowledgement BEFORE DELETE ON AiModelAuditRecords
			BEGIN SELECT RAISE(FAIL, 'fixture'); END;
			""", Token);
		await Delivery.DeliverAsync(first, Token);
		Assert.Equal(1, await Central.AuditLogs.CountAsync(Token));
		Assert.Equal(2, await Source.AiModelAuditRecords.CountAsync(Token));

		await Source.Database.ExecuteSqlRawAsync("DROP TRIGGER FailRegistryAcknowledgement", Token);
		await Delivery.DrainAsync(Token);
		await Delivery.DeliverAsync(first, Token);
		await Delivery.DeliverAsync(second, Token);
		Assert.Equal(0, await Source.AiModelAuditRecords.CountAsync(Token));
		var entries = await Central.AuditLogs.AsNoTracking().ToArrayAsync(Token);
		Assert.Equal(2, entries.Length);
		Assert.Single(entries, entry => entry.CorrelationId == $"ai-model-{first:N}" && entry.Action == "ai-model.binding.consented");
		Assert.Single(entries, entry => entry.CorrelationId == $"ai-model-{second:N}" && entry.Action == "ai-model.binding.revoked");
	}

	[Fact]
	public async Task WorkerDeliversPendingEventOnStartupAndStopsOnCancellationAsync()
	{
		var id = Delivery.Stage(Source, Tenant, Subject, Settings, "settings");
		await Source.SaveChangesAsync(Token);
		var acknowledged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		_engine.CreateFunction("fixture_registry_ack", () => acknowledged.TrySetResult());
		await Source.Database.ExecuteSqlRawAsync("""
			CREATE TRIGGER NotifyAcknowledged AFTER DELETE ON AiModelAuditRecords
			BEGIN SELECT fixture_registry_ack(); END;
			""", Token);
		using var worker = new AiModelAuditWorker(Delivery, NullLogger<AiModelAuditWorker>.Instance);
		await worker.StartAsync(Token);
		try
		{
			await acknowledged.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
		}
		finally
		{
			await worker.StopAsync(Token);
		}
		Assert.True(worker.ExecuteTask!.IsCompleted);
		Assert.False(await Source.AiModelAuditRecords.AnyAsync(Token));
		Assert.True(await Central.AuditLogs.AnyAsync(row => row.CorrelationId == $"ai-model-{id:N}", Token));
	}

	[Fact]
	public async Task WorkerWarnsWhenOutboxIsUnavailableAndStopsDuringRetryDelayAsync()
	{
		await Source.Database.ExecuteSqlRawAsync("ALTER TABLE AiModelAuditRecords RENAME TO UnavailableAuditOutbox", Token);
		var logger = new WorkerWarningLogger();
		using var worker = new AiModelAuditWorker(Delivery, logger);
		await worker.StartAsync(Token);
		try
		{
			var warning = await logger.Warning.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
			Assert.Equal(4014, warning.Id);
			Assert.Equal("Registry audit outbox could not be read. Delivery will retry.", warning.Message);
		}
		finally
		{
			await worker.StopAsync(Token);
		}
		var completed = Assert.IsAssignableFrom<Task>(worker.ExecuteTask);
		Assert.True(completed.IsCompleted);
		Assert.False(completed.IsFaulted);
	}

	[Fact]
	public async Task RollingBackTheBusinessTransactionAlsoDiscardsItsAuditEventAsync()
	{
		Guid id;
		await using (var change = await Source.Database.BeginTransactionAsync(Token))
		{
			Source.AiTenantSettings.Add(new AiTenantSettings { TenantId = Tenant, LocalOnly = true });
			id = Delivery.Stage(Source, Tenant, Subject, Settings, "settings");
			await Source.SaveChangesAsync(Token);
			await change.RollbackAsync(Token);
		}
		await Delivery.DeliverAsync(id, Token);
		Assert.False(await Source.AiTenantSettings.AnyAsync(Token));
		Assert.False(await Source.AiModelAuditRecords.AnyAsync(Token));
		Assert.False(await Central.AuditLogs.AnyAsync(Token));
	}

	[Theory]
	[InlineData("ai-model.connection.tested", "private-canary")]
	[InlineData("ai-model.connection.tested", " 2281dd46-2501-4f34-955d-bee9bc9e6387 ")]
	[InlineData("ai-model.binding.assigned", "private-canary")]
	[InlineData("ai-model.settings.updated", "private-canary")]
	[InlineData("private-canary", "settings")]
	public void RejectsUnrecognizedActionsAndFreeTextResources(string action, string resource)
	{
		var error = Assert.Throws<ArgumentException>(() => Delivery.Stage(Source, Tenant, Subject, action, resource));
		Assert.DoesNotContain("private-canary", error.Message, StringComparison.Ordinal);
		Assert.Empty(Source.ChangeTracker.Entries<AiModelAuditRecord>());
	}

	private sealed class WorkerWarningLogger : ILogger<AiModelAuditWorker>
	{
		internal TaskCompletionSource<(int Id, string Message)> Warning { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
		public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
		{
			if (logLevel == LogLevel.Warning)
			{
				Warning.TrySetResult((eventId.Id, formatter(state, exception)));
			}
		}
	}
}
