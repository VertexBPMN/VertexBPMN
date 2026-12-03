using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.Modeling;

public sealed class RegistryModelingClientTests
{
	private const string Tenant = RegistryModelingClientHost.Tenant;
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Theory]
	[InlineData("complete.json")]
	[InlineData("complete-json.json")]
	public async Task MissingScopeUsesLegacyGoldenWithoutRegistryDependenciesAsync(string fixture)
	{
		await using var host = RegistryModelingClientHost.WithoutRegistry(fixture);
		await CheckGoldenAsync(host, fixture);
	}

	[Theory]
	[InlineData("complete.json")]
	[InlineData("complete-json.json")]
	public async Task FlagOffUsesLegacyGoldenDespiteExistingAssignmentAsync(string fixture)
	{
		await using var host = await RegistryModelingClientHost.WithRegistryAsync(false, fixture);
		await host.BindAsync(Tenant, AiModelFeatures.Generate, "gebunden");
		using var active = host.Scope.Enter(Tenant, AiModelFeatures.Generate);
		await CheckGoldenAsync(host, fixture);
	}

	[Theory]
	[InlineData("complete.json")]
	[InlineData("complete-json.json")]
	public async Task UnassignedFeatureUsesLegacyGoldenEvenWhenTenantHasOtherBindingsAsync(string fixture)
	{
		await using var host = await RegistryModelingClientHost.WithRegistryAsync(true, fixture);
		await host.BindAsync(Tenant, AiModelFeatures.Change, "nur-aenderungen");
		using var active = host.Scope.Enter(Tenant, AiModelFeatures.Generate);
		await CheckGoldenAsync(host, fixture);
	}

	private static async Task CheckGoldenAsync(RegistryModelingClientHost host, string fixture)
	{
		var client = host.Client;
		var text = fixture == "complete-json.json"
			? await client.CompleteJsonAsync(OllamaGoldenRequestTests.SystemInstructions, OllamaGoldenRequestTests.UserData, Token)
			: await client.CompleteAsync(OllamaGoldenRequestTests.SystemInstructions, OllamaGoldenRequestTests.UserData, Token);
		Assert.Equal("{}", text);
		Assert.Equal("fixture", client.ModelVersion);
		Assert.Equal(1, host.Legacy.Calls);
		Assert.Empty(host.RegisteredModels);
		host.Credentials.VerifyNoOtherCalls();
	}

	[Theory]
	[InlineData("LocalEndpoint", false)]
	[InlineData("LocalEndpoint", true)]
	[InlineData("ApiKey", false)]
	[InlineData("ApiKey", true)]
	public async Task BoundFeatureUsesRegisteredProtocolAndReportsItsModelAsync(string kind, bool json)
	{
		await using var host = await RegistryModelingClientHost.WithRegistryAsync(true);
		await host.BindAsync(Tenant, AiModelFeatures.Generate, "gebunden", kind);
		using var active = host.Scope.Enter(Tenant, AiModelFeatures.Generate);
		var client = host.Client;
		var response = json ? await client.CompleteJsonAsync("Anweisung", "Daten", Token) : await client.CompleteAsync("Anweisung", "Daten", Token);
		Assert.Equal("""{"model":"gebunden"}""", response);
		Assert.Equal("gebunden", Assert.Single(host.RegisteredModels));
		Assert.Equal("gebunden", client.ModelVersion);
		Assert.Equal(0, host.Legacy.Calls);
		var connection = await new AiModelQueries(host.Database, Tenant).Connections.AsNoTracking().SingleAsync(Token);
		Assert.NotNull(connection.LastUsedAt);
	}

	[Fact]
	public async Task NestedScopeRestoresPreviousTenantFeatureAndModelAsync()
	{
		await using var host = await RegistryModelingClientHost.WithRegistryAsync(true);
		await host.BindAsync(Tenant, AiModelFeatures.Generate, "entwurf");
		await host.BindAsync("zweiter", AiModelFeatures.Change, "aenderung");
		var client = host.Client;
		using (host.Scope.Enter(Tenant, AiModelFeatures.Generate))
		{
			await client.CompleteAsync("Anweisung", "Daten", Token);
			using (host.Scope.Enter("zweiter", AiModelFeatures.Change))
			{
				await client.CompleteAsync("Anweisung", "Daten", Token);
				Assert.Equal("aenderung", client.ModelVersion);
			}
			await client.CompleteAsync("Anweisung", "Daten", Token);
			Assert.Equal("entwurf", client.ModelVersion);
		}
		Assert.Equal("fixture", client.ModelVersion);
		Assert.Equal(["entwurf", "aenderung", "entwurf"], host.RegisteredModels.ToArray());
		Assert.Equal(0, host.Legacy.Calls);
	}

	[Fact]
	public async Task ConcurrentRequestScopesRouteIdenticalFeaturesToTheirOwnTenantsAsync()
	{
		await using var host = await RegistryModelingClientHost.WithRegistryAsync(true);
		await host.BindAsync(Tenant, AiModelFeatures.Generate, "erstes");
		await host.BindAsync("zweiter", AiModelFeatures.Generate, "zweites");
		var enterCount = 0;
		var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		async Task<string> InvokeAsync(string tenant)
		{
			await using var request = host.CreateRequest();
			using var active = request.ServiceProvider.GetRequiredService<ModelingLlmScope>().Enter(tenant, AiModelFeatures.Generate);
			if (Interlocked.Increment(ref enterCount) == 2)
			{
				entered.TrySetResult();
			}
			await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
			var client = request.ServiceProvider.GetRequiredService<IModelingLlmClient>();
			await client.CompleteAsync("Anweisung", "Daten", Token);
			return client.ModelVersion;
		}
		var results = await Task.WhenAll(InvokeAsync(Tenant), InvokeAsync("zweiter"));
		Assert.Equal(["erstes", "zweites"], results);
		Assert.Equal(0, host.Legacy.Calls);
	}

	[Theory]
	[InlineData("Widerruf")]
	[InlineData("Nur lokal")]
	[InlineData("Deaktiviert")]
	public async Task DeniedRepairUsesNeitherRegisteredNorLegacyAfterSuccessfulFirstCallAsync(string change)
	{
		await using var host = await RegistryModelingClientHost.WithRegistryAsync(true);
		var id = await host.BindAsync(Tenant, AiModelFeatures.Generate, "cloud", "ApiKey");
		using var active = host.Scope.Enter(Tenant, AiModelFeatures.Generate);
		var client = host.Client;
		await client.CompleteAsync("Anweisung", "Daten", Token);
		await using var request = host.CreateRequest();
		var db = request.ServiceProvider.GetRequiredService<BpmnDbContext>();
		var queries = new AiModelQueries(db, Tenant);
		if (change == "Widerruf")
		{
			await request.ServiceProvider.GetRequiredService<AiModelUsagePolicy>().StageConsentRevocationAsync(Tenant, AiModelFeatures.Generate, Token);
		}
		else if (change == "Nur lokal")
		{
			db.AiTenantSettings.Add(new() { TenantId = Tenant, LocalOnly = true });
		}
		else
		{
			(await queries.Connections.SingleAsync(c => c.Id == id, Token)).Enabled = false;
		}
		await db.SaveChangesAsync(Token);
		await Assert.ThrowsAsync<ModelingProviderException>(() => client.CompleteJsonAsync("Reparatur", "Daten", Token));
		Assert.Equal("cloud", Assert.Single(host.RegisteredModels));
		Assert.Equal(0, host.Legacy.Calls);
	}

	[Fact]
	public async Task ReassignmentCanServeANewRequestButCannotReceiveAnExistingRepairsInputAsync()
	{
		await using var host = await RegistryModelingClientHost.WithRegistryAsync(true);
		await host.BindAsync(Tenant, AiModelFeatures.Generate, "vorher");
		var client = host.Client;
		using (host.Scope.Enter(Tenant, AiModelFeatures.Generate))
		{
			await client.CompleteAsync("Anweisung", "Daten", Token);
			await host.BindAsync(Tenant, AiModelFeatures.Generate, "nachher");
			await Assert.ThrowsAsync<ModelingProviderException>(() => client.CompleteJsonAsync("Reparatur", "Alter Entwurf", Token));
			Assert.Equal("vorher", Assert.Single(host.RegisteredModels));
		}
		using (host.Scope.Enter(Tenant, AiModelFeatures.Generate))
		{
			await client.CompleteAsync("Anweisung", "Neue Beschreibung", Token);
		}
		Assert.Equal(["vorher", "nachher"], host.RegisteredModels.ToArray());
		Assert.Equal(0, host.Legacy.Calls);
	}

	[Fact]
	public async Task ProviderTimeoutIsConvertedToCancellationWithoutCancellingCallerAsync()
	{
		await using var host = await RegistryModelingClientHost.WithRegistryAsync(true);
		await host.BindAsync(Tenant, AiModelFeatures.Generate, "lokal");
		host.ProviderStatus = System.Net.HttpStatusCode.GatewayTimeout;
		using var active = host.Scope.Enter(Tenant, AiModelFeatures.Generate);
		var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.Client.CompleteAsync("Anweisung", "Daten", Token));
		Assert.False(Token.IsCancellationRequested);
		Assert.Equal(Token, error.CancellationToken);
		Assert.Single(host.RegisteredModels);
		Assert.Equal(0, host.Legacy.Calls);
	}

	[Fact]
	public async Task CallerCancellationIsPreservedBeforeDispatchAsync()
	{
		await using var host = await RegistryModelingClientHost.WithRegistryAsync(true);
		await host.BindAsync(Tenant, AiModelFeatures.Generate, "lokal");
		using var active = host.Scope.Enter(Tenant, AiModelFeatures.Generate);
		using var cancelled = new CancellationTokenSource();
		await cancelled.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.Client.CompleteAsync("Anweisung", "Daten", cancelled.Token));
		Assert.Empty(host.RegisteredModels);
		Assert.Equal(0, host.Legacy.Calls);
	}
}
