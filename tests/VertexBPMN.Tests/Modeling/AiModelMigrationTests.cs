using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Modeling;

public sealed class AiModelMigrationTests
{
	private const string Previous = "20261130190235_ProcessModelDrafts";
	private const string Registry = "20261203120000_AiModelRegistry";
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public void CanonicalSnapshotMatchesTheCurrentModel()
	{
		using var db = new BpmnDbContext(new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite("Data Source=:memory:").Options);
		Assert.False(db.Database.HasPendingModelChanges());
	}

	[Fact]
	public async Task DisposableSqliteUpgradesPersistsAndRollsBackAsync()
	{
		await using var db = new BpmnDbContext(new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite("Data Source=:memory:").Options);
		await db.Database.OpenConnectionAsync(Token);
		await VerifyUpgradeAndRollbackAsync(db);
	}

	[Fact]
	[Trait("Category", "Phase3ExternalAcceptance")]
	public async Task DisposablePostgresUpgradesPersistsAndRollsBackAsync()
	{
		var adminConnectionString = Environment.GetEnvironmentVariable("VERTEXBPMN_TEST_POSTGRES_ADMIN");
		Assert.SkipUnless(!string.IsNullOrWhiteSpace(adminConnectionString), "Isoliertes PostgreSQL-Testsystem erforderlich.");
		await using var admin = new NpgsqlConnection(adminConnectionString);
		await admin.OpenAsync(Token);
		var name = $"aimodel_registry_{Guid.NewGuid():N}";
		await using (var create = PostgresTestDatabaseCommands.CreateValidated(admin, $"CREATE DATABASE \"{name}\""))
		{
			await create.ExecuteNonQueryAsync(Token);
		}

		try
		{
			var settings = new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = name, Pooling = false };
			await using var db = new BpmnDbContext(new DbContextOptionsBuilder<BpmnDbContext>().UseVertexNpgsql(settings.ConnectionString).Options);
			await VerifyUpgradeAndRollbackAsync(db);
		}
		finally
		{
			await using var drop = PostgresTestDatabaseCommands.CreateValidated(admin, $"DROP DATABASE \"{name}\" WITH (FORCE)");
			await drop.ExecuteNonQueryAsync(CancellationToken.None);
		}
	}

	private static async Task VerifyUpgradeAndRollbackAsync(BpmnDbContext db)
	{
		var migrator = db.GetService<IMigrator>();
		await migrator.MigrateAsync(Previous, Token);
		Assert.False(await db.FeatureFlags.AnyAsync(flag => flag.Name == "ai-models", Token));
		Assert.Equal(1, await db.FeatureFlags.Where(flag => flag.Name == "ai-modeling")
			.ExecuteUpdateAsync(setters => setters.SetProperty(flag => flag.Enabled, true), Token));

		await migrator.MigrateAsync(Registry, Token);
		Assert.Contains(Registry, await db.Database.GetAppliedMigrationsAsync(Token), StringComparer.Ordinal);
		Assert.False((await db.FeatureFlags.SingleAsync(flag => flag.Name == "ai-models", Token)).Enabled);
		Assert.True((await db.FeatureFlags.SingleAsync(flag => flag.Name == "ai-modeling", Token)).Enabled);
		await VerifyRegistryRoundTripAsync(db);

		await migrator.MigrateAsync(Previous, Token);
		Assert.DoesNotContain(Registry, await db.Database.GetAppliedMigrationsAsync(Token), StringComparer.Ordinal);
		Assert.False(await db.FeatureFlags.AnyAsync(flag => flag.Name == "ai-models", Token));
		Assert.True(await db.FeatureFlags.AnyAsync(flag => flag.Name == "ai-modeling" && flag.Enabled, Token));
	}

	private static async Task VerifyRegistryRoundTripAsync(BpmnDbContext db)
	{
		const string tenant = "roundtrip-tenant";
		const string dataClasses = """["Beschreibungstext"]""";
		var timestamp = new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);
		var model = AiModelPersistenceTests.Connection(tenant, Guid.NewGuid());
		model.TimeoutSeconds = 12;
		model.LastTestAt = timestamp;
		model.LastTestLatencyMs = 37;
		model.LastTestStatus = "success";
		db.AiModelConnections.Add(model);
		db.AiFeatureBindings.Add(new AiFeatureBinding
		{
			TenantId = tenant,
			FeatureKey = "modeling.generate",
			ConnectionId = model.Id,
			ConsentedBy = "administrator",
			ConsentedAt = timestamp,
			ConsentedDataClasses = dataClasses
		});
		db.AiTenantSettings.Add(new AiTenantSettings { TenantId = tenant, LocalOnly = true });
		await db.SaveChangesAsync(Token);
		db.ChangeTracker.Clear();

		var stored = new AiModelQueries(db, tenant);
		var connection = await stored.Connections.SingleAsync(Token);
		Assert.Equal((model.Id, 12, timestamp, 37, "success"),
			(connection.Id, connection.TimeoutSeconds, connection.LastTestAt, connection.LastTestLatencyMs, connection.LastTestStatus));
		var binding = await stored.Bindings.SingleAsync(Token);
		Assert.Equal((model.Id, timestamp, "administrator", dataClasses),
			(binding.ConnectionId, binding.ConsentedAt, binding.ConsentedBy, binding.ConsentedDataClasses));
		Assert.True((await stored.Settings.SingleAsync(Token)).LocalOnly);
	}
}
