using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.AiModels;

public sealed partial class AiModelUsagePolicyTests : IAsyncLifetime
{
	private const string Tenant = "werkstatt";
	private const string Feature = AiModelFeatures.Generate;
	private readonly BpmnDbContext _db = new(new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite("Data Source=:memory:").Options);
	private readonly AiModelConnection _cloud = Connection("ApiKey", "openai-chat", "https://provider.test/v1/");
	private readonly AiModelConnection _local = Connection("LocalEndpoint", "ollama", "http://localhost:11434/");
	private static CancellationToken Token => TestContext.Current.CancellationToken;
	private AiModelUsagePolicy Policy => new(_db, TimeProvider.System);

	public async ValueTask InitializeAsync()
	{
		await _db.Database.OpenConnectionAsync(Token);
		await _db.Database.EnsureCreatedAsync(Token);
		_db.AddRange(_cloud, _local, new AiTenantSettings { TenantId = Tenant });
		await _db.SaveChangesAsync(Token);
	}

	public ValueTask DisposeAsync() => _db.DisposeAsync();

	private static AiModelConnection Connection(string kind, string protocol, string baseUrl) => new()
	{
		TenantId = Tenant,
		Name = kind,
		Kind = kind,
		Protocol = protocol,
		BaseUrl = baseUrl,
		Model = "stub-model"
	};

	private async Task BindCloudAsync(string feature = Feature)
	{
		await Policy.StageBindingAsync(Tenant, feature, _cloud.Id, "admin", _cloud.Version, Token);
		await _db.SaveChangesAsync(Token);
	}

	private BpmnDbContext OpenReader() =>
		new(new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite(_db.Database.GetDbConnection()).Options);

	private static async Task AssertRejectedAsync(AiModelUsageFailure expected, Func<Task> action)
	{
		var error = await Assert.ThrowsAsync<AiModelUsageException>(action);
		Assert.Equal(expected, error.Failure);
	}

	[Fact]
	public async Task MissingBindingAllowsFallback()
	{
		Assert.Null(await Policy.ResolveAsync(Tenant, Feature, Token));
	}

	[Fact]
	public async Task ACloudBindingRequiresExplicitConsentToCurrentConnectionVersion()
	{
		await AssertRejectedAsync(AiModelUsageFailure.ConsentRequired,
			() => Policy.StageBindingAsync(Tenant, Feature, _cloud.Id, "admin", null, Token));
		await AssertRejectedAsync(AiModelUsageFailure.StaleConsent,
			() => Policy.StageBindingAsync(Tenant, Feature, _cloud.Id, "admin", _cloud.Version + 1, Token));
		Assert.False(await _db.AiFeatureBindings.AnyAsync(Token));
	}

	[Fact]
	public async Task ConsentRecordsServerDataClassesAdministratorAndUtcTimestamp()
	{
		var before = DateTime.UtcNow;
		await BindCloudAsync();
		var binding = await _db.AiFeatureBindings.SingleAsync(Token);
		Assert.Equal("admin", binding.ConsentedBy);
		Assert.InRange(binding.ConsentedAt!.Value, before, DateTime.UtcNow);
		Assert.Equal(["Beschreibungstext", "Entwurf und Diagnosen bei Reparaturen"],
			JsonSerializer.Deserialize<string[]>(binding.ConsentedDataClasses), StringComparer.Ordinal);
		Assert.Equal(_cloud.Id, (await Policy.ResolveAsync(Tenant, Feature, Token))?.Id);
	}

	[Fact]
	public async Task LocalOnlyAllowsLocalAssignmentAndProbeWithoutCloudConsent()
	{
		await SetLocalOnlyAsync();
		var binding = await Policy.StageBindingAsync(Tenant, Feature, _local.Id, "admin", null, Token);
		await _db.SaveChangesAsync(Token);
		Assert.Null(binding.ConsentedAt);
		Assert.Equal(_local.Id, (await Policy.ResolveAsync(Tenant, Feature, Token))?.Id);
		Assert.Equal(_local.Id, (await Policy.ResolveTestAsync(Tenant, _local.Id, Token)).Id);
	}

	[Fact]
	public async Task LocalOnlyStopsNewCloudAssignmentAndAllCloudTrafficIncludingProbes()
	{
		await BindCloudAsync();
		var reader = Policy;
		Assert.NotNull(await reader.ResolveAsync(Tenant, Feature, Token));
		await SetLocalOnlyAsync();
		await AssertRejectedAsync(AiModelUsageFailure.LocalOnly,
			() => reader.StageBindingAsync(Tenant, AiModelFeatures.Change, _cloud.Id, "admin", _cloud.Version, Token));

		var sends = 0;
		await AssertRejectedAsync(AiModelUsageFailure.LocalOnly, async () =>
		{
			await reader.ResolveAsync(Tenant, Feature, Token);
			++sends;
		});
		await AssertRejectedAsync(AiModelUsageFailure.LocalOnly, async () =>
		{
			await reader.ResolveTestAsync(Tenant, _cloud.Id, Token);
			++sends;
		});
		Assert.Equal(0, sends);
	}

	private async Task SetLocalOnlyAsync()
	{
		await using var admin = OpenReader();
		await new AiModelQueries(admin, Tenant).Settings.ExecuteUpdateAsync(s => s.SetProperty(x => x.LocalOnly, true), Token);
	}

	[Fact]
	public async Task RevokedConsentKeepsAssignmentAndBlocksNextCompletionInExistingScope()
	{
		await BindCloudAsync();
		var reader = Policy;
		Assert.NotNull(await reader.ResolveAsync(Tenant, Feature, Token));
		await using var admin = OpenReader();
		await new AiModelUsagePolicy(admin, TimeProvider.System).StageConsentRevocationAsync(Tenant, Feature, Token);
		await admin.SaveChangesAsync(Token);
		await AssertRejectedAsync(AiModelUsageFailure.ConsentRequired, () => reader.ResolveAsync(Tenant, Feature, Token));
		Assert.True(await new AiModelQueries(_db, Tenant).Bindings.AnyAsync(b => b.ConnectionId == _cloud.Id, Token));
	}

	[Theory]
	[InlineData("[]")]
	[InlineData("[\"Prozessmodell\"]")]
	[InlineData("unlesbar")]
	public async Task MissingWrongOrDamagedDataClassEvidenceBlocksCloud(string classes)
	{
		await BindCloudAsync();
		await new AiModelQueries(_db, Tenant).Bindings.ExecuteUpdateAsync(s => s.SetProperty(b => b.ConsentedDataClasses, classes), Token);
		await AssertRejectedAsync(AiModelUsageFailure.ConsentRequired, () => Policy.ResolveAsync(Tenant, Feature, Token));
	}
}
