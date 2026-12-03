using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Sdk;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Modeling;

public sealed class RegistryModelingRouteTests
{
	[Fact]
	public async Task CreateAndChangeRequestsExposeAuthenticatedTenantAndDistinctFeaturesAtModelCallAsync()
	{
		var token = TestContext.Current.CancellationToken;
		var observed = new ConcurrentQueue<(string TenantId, string Feature)>();
		await using var api = new CustomWebApplicationFactory().WithTestServices(services =>
			services.AddScoped<IModelingLlmClient>(sp => new ObservingClient(sp.GetRequiredService<ModelingLlmScope>(), observed)));
		using var http = api.CreateClient();
		await using (var setup = api.Services.CreateAsyncScope())
		{
			var db = setup.ServiceProvider.GetRequiredService<BpmnDbContext>();
			await db.FeatureFlags.Where(flag => flag.Name == "ai-modeling")
				.ExecuteUpdateAsync(setters => setters.SetProperty(flag => flag.Enabled, true), token);
		}

		var sdk = new VertexBpmnClient(http);
		var draft = await sdk.CreateModelingDraftAsync("Freigabegrenze", token);
		var instruction = ModelingChangeFixtures.Changes[0].GetProperty("instruction").GetString()!;
		var preview = await sdk.ProposeModelingChangeAsync(draft.Id, draft.Revision, instruction, token);

		Assert.NotEmpty(preview.Operations);
		Assert.Equal([("vertexbpmn", AiModelFeatures.Generate), ("vertexbpmn", AiModelFeatures.Change)], observed.ToArray());
	}

	private sealed class ObservingClient(ModelingLlmScope scope, ConcurrentQueue<(string TenantId, string Feature)> observed) : IModelingLlmClient
	{
		public string ModelVersion => "mvc-test";

		public Task<string> CompleteAsync(string systemInstructions, string userData, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var operation = Assert.IsType<ModelingLlmScope.Operation>(scope.Current);
			observed.Enqueue((operation.TenantId, operation.FeatureKey));
			using var payload = JsonDocument.Parse(userData);
			return Task.FromResult(payload.RootElement.TryGetProperty("instruction", out var instruction)
				? ModelingChangeFixtures.Response(instruction.GetString()!)
				: ModelingChangeFixtures.Invoice);
		}
	}
}
