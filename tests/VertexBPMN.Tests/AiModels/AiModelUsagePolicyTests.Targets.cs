using Microsoft.EntityFrameworkCore;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.AiModels;

public sealed partial class AiModelUsagePolicyTests
{
	[Theory]
	[InlineData("anthropic-messages", "https://provider.test/v1/", "stub-model")]
	[InlineData("openai-chat", "https://changed.test/v1/", "stub-model")]
	[InlineData("openai-chat", "https://provider.test/v1/", "changed-model")]
	public async Task ChangingCloudProtocolUrlOrModelRevokesEveryBoundFeature(string protocol, string destination, string model)
	{
		await BindCloudAsync();
		await BindCloudAsync(AiModelFeatures.Change);
		await Policy.StageConnectionTargetAsync(Tenant, _cloud.Id, new AiModelTarget("ApiKey", protocol, new Uri(destination), model), Token);
		await _db.SaveChangesAsync(Token);
		await AssertRejectedAsync(AiModelUsageFailure.ConsentRequired, () => Policy.ResolveAsync(Tenant, Feature, Token));
		await AssertRejectedAsync(AiModelUsageFailure.ConsentRequired, () => Policy.ResolveAsync(Tenant, AiModelFeatures.Change, Token));
	}

	[Fact]
	public async Task ChangingMetadataForTheSameDestinationPreservesItsConsent()
	{
		await BindCloudAsync();
		var connection = await Policy.StageConnectionTargetAsync(Tenant, _cloud.Id,
			new AiModelTarget(_cloud.Kind, _cloud.Protocol, new Uri(_cloud.BaseUrl), _cloud.Model), Token);
		connection.Name = "Buchhaltung";
		await _db.SaveChangesAsync(Token);
		Assert.Equal("Buchhaltung", (await Policy.ResolveAsync(Tenant, Feature, Token))?.Name);
	}

	[Fact]
	public async Task CannotReplaceARevokedCloudTargetWithLocalKindWhileBound()
	{
		await BindCloudAsync();
		await Policy.StageConsentRevocationAsync(Tenant, Feature, Token);
		await _db.SaveChangesAsync(Token);
		await AssertRejectedAsync(AiModelUsageFailure.BoundKindChange, () => Policy.StageConnectionTargetAsync(Tenant, _cloud.Id,
			new AiModelTarget("LocalEndpoint", "ollama", new Uri("http://localhost:11434/"), "lokal"), Token));
		await AssertRejectedAsync(AiModelUsageFailure.ConsentRequired, () => Policy.ResolveAsync(Tenant, Feature, Token));
	}

	[Fact]
	public async Task PendingFirstConsentCannotCommitAfterAConcurrentTargetChange()
	{
		await Policy.StageBindingAsync(Tenant, Feature, _cloud.Id, "admin", _cloud.Version, Token);
		await using var editor = OpenReader();
		await new AiModelUsagePolicy(editor, TimeProvider.System).StageConnectionTargetAsync(Tenant, _cloud.Id,
			new AiModelTarget("ApiKey", _cloud.Protocol, new Uri("https://changed.test/v1/"), _cloud.Model), Token);
		await editor.SaveChangesAsync(Token);
		await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => _db.SaveChangesAsync(Token));
		Assert.False(await editor.AiFeatureBindings.AnyAsync(Token));
	}

	[Fact]
	public async Task ChatCanBeAssignedButCannotInvokeAModel()
	{
		await BindCloudAsync(AiModelFeatures.ChatRouting);
		Assert.Equal("Nutzernachricht", Assert.Single(AiModelFeatures.DataClasses(AiModelFeatures.ChatRouting)));
		await AssertRejectedAsync(AiModelUsageFailure.ReservedFeature,
			() => Policy.ResolveAsync(Tenant, AiModelFeatures.ChatRouting, Token));
	}

	[Fact]
	public async Task ReassignmentOrProbeCannotAddressAnotherTenantsConnection()
	{
		await BindCloudAsync();
		await AssertRejectedAsync(AiModelUsageFailure.UnknownConnection,
			() => Policy.StageBindingAsync("anderer", Feature, _cloud.Id, "admin", _cloud.Version, Token));
		await AssertRejectedAsync(AiModelUsageFailure.UnknownConnection, () => Policy.ResolveTestAsync("anderer", _cloud.Id, Token));
		Assert.Null(await Policy.ResolveAsync("anderer", Feature, Token));
	}

	[Theory]
	[InlineData("LocalEndpoint", "anthropic-messages")]
	[InlineData("ApiKey", "ollama")]
	[InlineData("anders", "openai-chat")]
	public async Task UnexpectedStoredKindOrProtocolBlocksResolvedConnectionAndProbe(string kind, string protocol)
	{
		await BindCloudAsync();
		await new AiModelQueries(_db, Tenant).Connections.Where(c => c.Id == _cloud.Id)
			.ExecuteUpdateAsync(s => s.SetProperty(c => c.Kind, kind).SetProperty(c => c.Protocol, protocol), Token);
		await AssertRejectedAsync(AiModelUsageFailure.InvalidConnection, () => Policy.ResolveAsync(Tenant, Feature, Token));
		await AssertRejectedAsync(AiModelUsageFailure.InvalidConnection, () => Policy.ResolveTestAsync(Tenant, _cloud.Id, Token));
	}

	[Fact]
	public async Task DisablingAnAssignedModelStopsCompletionsAndProbes()
	{
		await BindCloudAsync();
		await new AiModelQueries(_db, Tenant).Connections.Where(c => c.Id == _cloud.Id)
			.ExecuteUpdateAsync(s => s.SetProperty(c => c.Enabled, false), Token);
		await AssertRejectedAsync(AiModelUsageFailure.DisabledConnection, () => Policy.ResolveAsync(Tenant, Feature, Token));
		await AssertRejectedAsync(AiModelUsageFailure.DisabledConnection, () => Policy.ResolveTestAsync(Tenant, _cloud.Id, Token));
	}

	[Fact]
	public async Task UnknownFeatureMissingAssignmentAndEmptyAdministratorAreRejected()
	{
		await AssertRejectedAsync(AiModelUsageFailure.UnknownFeature, () => Policy.ResolveAsync(Tenant, "unbekannt", Token));
		await AssertRejectedAsync(AiModelUsageFailure.UnknownBinding, () => Policy.StageConsentRevocationAsync(Tenant, Feature, Token));
		await AssertRejectedAsync(AiModelUsageFailure.InvalidSubject,
			() => Policy.StageBindingAsync(Tenant, Feature, _cloud.Id, " ", _cloud.Version, Token));
	}

	[Fact]
	public async Task LocalAssignmentRejectsCloudConsentRevocation()
	{
		await Policy.StageBindingAsync(Tenant, Feature, _local.Id, "admin", null, Token);
		await _db.SaveChangesAsync(Token);
		await AssertRejectedAsync(AiModelUsageFailure.InvalidConnection, () => Policy.StageConsentRevocationAsync(Tenant, Feature, Token));
		Assert.Equal(_local.Id, (await Policy.ResolveAsync(Tenant, Feature, Token))?.Id);
	}
}
