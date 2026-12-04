using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.Modeling;

public sealed class AiModelPersistenceTests : IAsyncLifetime
{
	private const string FirstTenant = "registry-a";
	private const string SecondTenant = "registry-b";
	private const string Feature = "modeling.generate";
	private readonly BpmnDbContext _database = new(new DbContextOptionsBuilder<BpmnDbContext>()
		.UseSqlite("Data Source=:memory:;Foreign Keys=True").Options);
	private readonly Guid _firstId = Guid.NewGuid();
	private readonly Guid _secondId = Guid.NewGuid();
	private static CancellationToken Token => TestContext.Current.CancellationToken;
	private AiModelQueries First => new(_database, FirstTenant);
	private AiModelQueries Second => new(_database, SecondTenant);

	public async ValueTask InitializeAsync()
	{
		await _database.Database.OpenConnectionAsync(Token);
		await _database.Database.EnsureCreatedAsync(Token);
		_database.AiModelConnections.AddRange(Connection(FirstTenant, _firstId), Connection(SecondTenant, _secondId));
		_database.AiFeatureBindings.AddRange(Binding(FirstTenant, _firstId), Binding(SecondTenant, _secondId));
		_database.AiTenantSettings.AddRange(new AiTenantSettings { TenantId = FirstTenant },
			new AiTenantSettings { TenantId = SecondTenant, LocalOnly = true });
		await _database.SaveChangesAsync(Token);
		_database.ChangeTracker.Clear();
	}

	public ValueTask DisposeAsync() => _database.DisposeAsync();

	[Fact]
	public async Task ConnectionsExposeOnlyTheRequestedTenantEvenWhenNamesMatchAsync()
	{
		Assert.Equal(_firstId, (await First.Connections.SingleAsync(Token)).Id);
		Assert.Equal(_secondId, (await Second.Connections.SingleAsync(Token)).Id);
		Assert.Null(await First.Connections.SingleOrDefaultAsync(connection => connection.Id == _secondId, Token));
	}

	[Fact]
	public async Task EachTenantResolvesItsOwnBindingForTheSameFeatureAsync()
	{
		Assert.Equal(_firstId, (await First.Bindings.SingleAsync(binding => binding.FeatureKey == Feature, Token)).ConnectionId);
		Assert.Equal(_secondId, (await Second.Bindings.SingleAsync(binding => binding.FeatureKey == Feature, Token)).ConnectionId);
	}

	[Fact]
	public async Task SettingsExposeOnlyTheRequestedTenantAsync()
	{
		Assert.False((await First.Settings.SingleAsync(Token)).LocalOnly);
		Assert.True((await Second.Settings.SingleAsync(Token)).LocalOnly);
	}

	[Fact]
	public async Task AnUpdateAddressedToAForeignConnectionChangesNoRowsAsync()
	{
		Assert.Equal(0, await First.Connections.Where(connection => connection.Id == _secondId)
			.ExecuteUpdateAsync(setters => setters.SetProperty(connection => connection.Enabled, false), Token));
		Assert.True((await Second.Connections.SingleAsync(Token)).Enabled);
	}

	[Fact]
	public async Task DeletingATenantBindingPreservesTheOtherTenantsAssignmentAsync()
	{
		Assert.Equal(1, await First.Bindings.Where(binding => binding.FeatureKey == Feature).ExecuteDeleteAsync(Token));
		Assert.False(await First.Bindings.AnyAsync(Token));
		Assert.Equal(_secondId, (await Second.Bindings.SingleAsync(Token)).ConnectionId);
	}

	[Fact]
	public async Task UpdatingLocalOnlyPreservesTheOtherTenantsSettingsAsync()
	{
		await _database.AiTenantSettings.Where(settings => settings.TenantId == FirstTenant)
			.ExecuteUpdateAsync(setters => setters.SetProperty(settings => settings.LocalOnly, true), Token);
		Assert.Equal(1, await Second.Settings.ExecuteUpdateAsync(setters => setters.SetProperty(settings => settings.LocalOnly, false), Token));
		Assert.True((await First.Settings.SingleAsync(Token)).LocalOnly);
		Assert.False((await Second.Settings.SingleAsync(Token)).LocalOnly);
	}

	[Fact]
	public async Task DatabaseRejectsBindingToAnotherTenantsConnectionAsync()
	{
		_database.AiFeatureBindings.Add(new AiFeatureBinding
		{
			TenantId = FirstTenant,
			FeatureKey = "modeling.change",
			ConnectionId = _secondId
		});
		await AssertConstraintViolationAsync();
	}

	[Fact]
	public async Task DatabasePreservesAssignmentsWhenABoundConnectionIsDeletedAsync()
	{
		_database.Remove(await First.Connections.SingleAsync(Token));
		await AssertConstraintViolationAsync();
		Assert.Equal(_firstId, (await First.Bindings.SingleAsync(Token)).ConnectionId);
	}

	[Fact]
	public async Task DatabaseRejectsRepeatedConnectionNamesWithinATenantAsync()
	{
		_database.AiModelConnections.Add(Connection(FirstTenant, Guid.NewGuid()));
		await AssertConstraintViolationAsync();
	}

	[Fact]
	public async Task DatabaseRejectsRepeatedFeatureAssignmentsWithinATenantAsync()
	{
		_database.AiFeatureBindings.Add(Binding(FirstTenant, _firstId));
		await AssertConstraintViolationAsync();
	}

	[Fact]
	public async Task StaleConnectionEditsCannotOverwriteANewerVersionAsync()
	{
		var stale = await First.Connections.SingleAsync(Token);
		await First.Connections.ExecuteUpdateAsync(setters => setters
			.SetProperty(connection => connection.Version, connection => connection.Version + 1)
			.SetProperty(connection => connection.Name, "Neu"), Token);
		stale.Name = "Veraltet";
		await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => _database.SaveChangesAsync(Token));
		_database.ChangeTracker.Clear();
		Assert.Equal("Neu", (await First.Connections.SingleAsync(Token)).Name);
	}

	private async Task AssertConstraintViolationAsync()
	{
		var exception = await Assert.ThrowsAsync<DbUpdateException>(() => _database.SaveChangesAsync(Token));
		const int sqliteConstraint = 19;
		Assert.Equal(sqliteConstraint, Assert.IsType<SqliteException>(exception.InnerException).SqliteErrorCode);
	}

	internal static AiModelConnection Connection(string tenantId, Guid id) => new()
	{
		Id = id,
		TenantId = tenantId,
		Name = "Lokal",
		Kind = "LocalEndpoint",
		Protocol = "ollama",
		BaseUrl = "http://127.0.0.1:11434/",
		Model = "fixture",
		CreatedAt = DateTime.UtcNow,
		UpdatedAt = DateTime.UtcNow
	};

	private static AiFeatureBinding Binding(string tenantId, Guid connectionId) => new()
	{
		TenantId = tenantId,
		FeatureKey = Feature,
		ConnectionId = connectionId
	};
}
