using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Sdk;
using VertexBPMN.Sdk.AiModels;

namespace VertexBPMN.Tests.AiModels;

public sealed partial class AiModelSdkTests(AiModelApiFixture host) : IClassFixture<AiModelApiFixture>
{
	private const string Generate = "modeling.generate";
	private static readonly string[] FeatureKeys = ["chat.routing", "modeling.change", Generate];
	private readonly string _tenant = $"m5-{Guid.NewGuid():N}";
	private static CancellationToken Token => TestContext.Current.CancellationToken;
	private VertexBpmnClient Admin => host.Sdk("Admin", _tenant);
	private VertexBpmnClient Manager => host.Sdk("ProcessManager", _tenant);

	private static AiModelConnectionWrite Local(string name = "Lokal") =>
		new(name, "LocalEndpoint", "ollama", "http://127.0.0.1:11434/", "fixture");

	private static AiModelConnectionWrite Cloud(string model = "fixture") =>
		new("Cloud", "ApiKey", "openai-chat", "https://models.example/v1/", model, ApiKey: Guid.NewGuid().ToString("N"));

	[Fact]
	public async Task ListAiModelConnectionsReturnsOnlyThisTenantsTypedRowsAsync()
	{
		var own = await Admin.CreateAiModelConnectionAsync(Local(), Token);
		var foreign = host.Sdk("Admin", $"m5-{Guid.NewGuid():N}");
		await foreign.CreateAiModelConnectionAsync(Local(), Token);
		var row = Assert.Single(await Manager.ListAiModelConnectionsAsync(Token));
		Assert.Equal(own.Id, row.Id);
		Assert.False(row.HasKey);
	}

	[Fact]
	public async Task GetAiModelConnectionReturnsTheRegisteredMetadataAsync()
	{
		var created = await Admin.CreateAiModelConnectionAsync(Cloud(), Token);
		var result = await Manager.GetAiModelConnectionAsync(created.Id, Token);
		Assert.Equal(created, result);
		Assert.True(result.HasKey);
		Assert.NotNull(result.KeyChangedAt);
	}

	[Fact]
	public async Task CreateAiModelConnectionRoundTripsOptionalSettingsAsync()
	{
		var request = Cloud() with { ReasoningEffort = "medium", TimeoutSeconds = 13, Enabled = false };
		var created = await Admin.CreateAiModelConnectionAsync(request, Token);
		Assert.NotEqual(Guid.Empty, created.Id);
		Assert.True(created.Version > 0);
		Assert.Equal(("ApiKey", "openai-chat", "fixture", "medium", 13, false),
			(created.Kind, created.Protocol, created.Model, created.ReasoningEffort, created.TimeoutSeconds, created.Enabled));
	}

	[Fact]
	public async Task UpdateAiModelConnectionPersistsTheNewVersionAsync()
	{
		var created = await Admin.CreateAiModelConnectionAsync(Local(), Token);
		var changed = await Admin.UpdateAiModelConnectionAsync(created.Id,
			Local("Umbenannt") with { ExpectedVersion = created.Version, Enabled = false }, Token);
		Assert.Equal(created.Id, changed.Id);
		Assert.True(changed.Version > created.Version);
		Assert.Equal("Umbenannt", changed.Name);
		Assert.False((await Manager.GetAiModelConnectionAsync(changed.Id, Token)).Enabled);
	}

	[Fact]
	public async Task DeleteAiModelConnectionRemovesOnlyTheVersionedTargetAsync()
	{
		var target = await Admin.CreateAiModelConnectionAsync(Local("Ziel"), Token);
		var other = await Admin.CreateAiModelConnectionAsync(Local("Anderes Modell"), Token);
		await Admin.DeleteAiModelConnectionAsync(target.Id, target.Version, Token);
		Assert.Equal(other.Id, Assert.Single(await Manager.ListAiModelConnectionsAsync(Token)).Id);
		var error = await Assert.ThrowsAsync<HttpRequestException>(() => Manager.GetAiModelConnectionAsync(target.Id, Token));
		Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
	}

	[Theory]
	[InlineData("fixture", "Success", null)]
	[InlineData("rate-limit", "RateLimit", 7)]
	public async Task TestAiModelConnectionDeserializesTheProviderOutcomeAsync(string model, string status, int? retryAfter)
	{
		var created = await Admin.CreateAiModelConnectionAsync(Cloud(model), Token);
		var probe = await Admin.TestAiModelConnectionAsync(created.Id, Token);
		Assert.Equal(status, probe.Status);
		Assert.Equal(retryAfter, probe.RetryAfterSeconds);
		Assert.True(probe.LatencyMs >= 0);
		Assert.Equal(probe.TestedAt, (await Manager.GetAiModelConnectionAsync(created.Id, Token)).LastTestAt);
	}

	[Fact]
	public async Task ReplaceAiModelKeyRotatesTheStoredCredentialAsync()
	{
		var created = await Admin.CreateAiModelConnectionAsync(Cloud(), Token);
		var key = Guid.NewGuid().ToString("N");
		var updated = await Admin.ReplaceAiModelKeyAsync(created.Id, new AiModelKeyWrite(key, created.Version), Token);
		Assert.True(updated.HasKey);
		Assert.True(updated.Version > created.Version);
		Assert.NotNull(updated.KeyChangedAt);
		await using var scope = host.Scope();
		var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
		var credentialId = await db.AiModelConnections.Where(c => c.TenantId == _tenant && c.Id == created.Id)
			.Select(c => c.CredentialId).SingleAsync(Token);
		Assert.NotNull(credentialId);
		var store = scope.ServiceProvider.GetRequiredService<ICredentialService>();
		var stored = await store.ResolveSecretAsync(_tenant, credentialId, "apiKey", Token);
		var matches = string.Equals(key, stored, StringComparison.Ordinal);
		Assert.True(matches, "Der gespeicherte Schlüssel entspricht nicht der Rotation.");
	}

	[Fact]
	public async Task ListAiModelBindingsReturnsAllThreeFeatureContractsAsync()
	{
		var rows = await Manager.ListAiModelBindingsAsync(Token);
		Assert.Equal(FeatureKeys, rows.Select(row => row.FeatureKey).Order(StringComparer.Ordinal), StringComparer.Ordinal);
		Assert.All(rows, row =>
		{
			Assert.Null(row.ConnectionId);
			Assert.NotEmpty(row.DataClasses);
			Assert.Equal(0, row.Version);
		});
	}

	[Theory]
	[InlineData(Generate)]
	[InlineData("modeling.change")]
	[InlineData("chat.routing")]
	public async Task SetAiModelBindingAddressesEachDottedFeatureKeyAsync(string featureKey)
	{
		var created = await Admin.CreateAiModelConnectionAsync(Local(), Token);
		var binding = await Admin.SetAiModelBindingAsync(featureKey, new(created.Id, 0), Token);
		Assert.Equal(featureKey, binding.FeatureKey);
		Assert.Equal(created.Id, binding.ConnectionId);
		Assert.False(binding.IsBlocked);
		Assert.True(binding.Version > 0);
	}

	[Fact]
	public async Task RemoveAiModelBindingClearsTheSelectedFeatureAsync()
	{
		var created = await Admin.CreateAiModelConnectionAsync(Local(), Token);
		var binding = await Admin.SetAiModelBindingAsync(Generate, new(created.Id, 0), Token);
		await Admin.RemoveAiModelBindingAsync(Generate, binding.Version, Token);
		var rows = await Manager.ListAiModelBindingsAsync(Token);
		Assert.Null(Assert.Single(rows, row => row.FeatureKey == Generate).ConnectionId);
		Assert.Equal(created.Id, (await Manager.GetAiModelConnectionAsync(created.Id, Token)).Id);
	}

	[Fact]
	public async Task RevokeAiModelConsentMarksTheCloudAssignmentAsBlockedAsync()
	{
		var created = await Admin.CreateAiModelConnectionAsync(Cloud(), Token);
		var binding = await Admin.SetAiModelBindingAsync(Generate, new(created.Id, 0, created.Version), Token);
		Assert.NotNull(binding.ConsentedAt);
		var revoked = await Admin.RevokeAiModelConsentAsync(Generate, binding.Version, Token);
		Assert.Equal(created.Id, revoked.ConnectionId);
		Assert.True(revoked.RequiresConsent);
		Assert.True(revoked.IsBlocked);
		Assert.Null(revoked.ConsentedAt);
		Assert.True(revoked.Version > binding.Version);
	}

	[Fact]
	public async Task GetAiModelSettingsReturnsTheTenantDefaultAsync()
	{
		var settings = await Manager.GetAiModelSettingsAsync(Token);
		Assert.Equal(new AiModelSettings(false, 0), settings);
	}

	[Fact]
	public async Task SetAiModelSettingsPersistsLocalOnlyForTheTenantAsync()
	{
		var settings = await Admin.SetAiModelSettingsAsync(new(true, 0), Token);
		Assert.True(settings.LocalOnly);
		Assert.True(settings.Version > 0);
		Assert.Equal(settings, await Manager.GetAiModelSettingsAsync(Token));
	}
}
