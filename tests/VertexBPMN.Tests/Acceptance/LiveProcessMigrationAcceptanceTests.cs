using Microsoft.Data.Sqlite;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Acceptance;

[Collection("IntegratedApi")]
[Trait("Category", "FullProductSupportAcceptance")]
public sealed class LiveProcessMigrationAcceptanceTests : IDisposable
{
	private readonly SqliteConnection _database;
	private readonly CustomWebApplicationFactory _factory;
	private readonly HttpClient _client;
	private readonly LiveProcessMigrationScenario _scenario;

	public LiveProcessMigrationAcceptanceTests(CustomWebApplicationFactory _, ITestOutputHelper output)
	{
		var connectionString = new SqliteConnectionStringBuilder
		{
			DataSource = $"migration_{Guid.NewGuid():N}",
			Mode = SqliteOpenMode.Memory,
			Cache = SqliteCacheMode.Shared,
			DefaultTimeout = 30,
			Pooling = false
		}.ToString();
		_database = new SqliteConnection(connectionString);
		_database.Open();
		_factory = new CustomWebApplicationFactory()
			.WithPersistentBpmnDatabase(connectionString)
			.WithLiveProcessMigrationEnabled();
		_client = _factory.CreateClient(output);
		_scenario = new LiveProcessMigrationScenario(_client);
	}

	[Fact]
	public Task FPS_MIGRATION_01_DryRun_Execute_Rollback_And_Target_Continuation_Are_Durable() => _scenario.VerifySnapshotRollbackAndContinuationAsync();

	[Fact]
	public Task FPS_MIGRATION_02_Event_Gateway_Tokens_Subscriptions_And_Jobs_Are_Mapped() => _scenario.VerifyEventGatewayMappingAsync();

	[Fact]
	public Task FPS_MIGRATION_03_Exact_Definition_Ids_Migrate_Between_Versions_Of_The_Same_Process_Key() => _scenario.VerifySameKeyVersionMigrationAsync();

	[Fact]
	public Task FPS_MIGRATION_04_Studio_Compatibility_Route_Uses_Qualified_Transactional_Migration() => _scenario.VerifyStudioCompatibilityAsync();

	[Fact]
	public Task FPS_MIGRATION_05_Cross_Tenant_Definition_Pairs_Are_Rejected() => _scenario.VerifyCrossTenantRejectionAsync();

	public void Dispose()
	{
		_client.Dispose();
		_factory.Dispose();
		_database.Dispose();
	}
}
