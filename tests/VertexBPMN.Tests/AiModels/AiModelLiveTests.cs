using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Sdk;
using VertexBPMN.Sdk.AiModels;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.AiModels;

[Trait("Category", "AiModelsLive")]
public sealed class AiModelLiveTests(ITestOutputHelper output)
{
	private const string Prefix = "VERTEXBPMN_AI_MODELS_LIVE_";
	private const string Feature = "modeling.generate";
	private const string Description = "Eine synthetische Rechnung geht ein. Drei menschliche Aufgaben folgen nacheinander: "
		+ "Rechnung erfassen, Rechnung prüfen, Rechnung freigeben. Danach endet der Prozess.";

	[Fact]
	public Task OllamaProbesAndGeneratesAProcessDraftAsync() => RunAsync("ollama");

	[Fact]
	public Task OpenAiProbesAndGeneratesAProcessDraftAsync() => RunAsync("openai");

	[Fact]
	public Task AnthropicProbesAndGeneratesAProcessDraftAsync() => RunAsync("anthropic");

	private async Task RunAsync(string provider)
	{
		Assert.SkipUnless(string.Equals(Environment.GetEnvironmentVariable(Prefix + "PROVIDER"), provider, StringComparison.Ordinal),
			"Den gewünschten Anbieter mit VERTEXBPMN_AI_MODELS_LIVE_PROVIDER explizit auswählen.");
		var request = CreateRequest(provider);
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		deadline.CancelAfter(TimeSpan.FromMinutes(2));
		var token = deadline.Token;
		await using var registry = new SqliteConnection($"Data Source=live-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False");
		await registry.OpenAsync(token);
		await using var host = new LiveHost(registry.ConnectionString);
		using var http = host.CreateClient();
		await using var scope = host.Services.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
		Assert.Equal(2, await db.FeatureFlags.Where(flag => flag.Name == "ai-models" || flag.Name == "ai-modeling")
			.ExecuteUpdateAsync(set => set.SetProperty(flag => flag.Enabled, true), token));
		var sdk = new VertexBpmnClient(http);

		var watch = Stopwatch.StartNew();
		var connection = await sdk.CreateAiModelConnectionAsync(request, token);
		var registrationMs = watch.ElapsedMilliseconds;
		watch.Restart();
		var probe = await sdk.TestAiModelConnectionAsync(connection.Id, token);
		var probeMs = watch.ElapsedMilliseconds;
		Assert.Equal("Success", probe.Status);
		watch.Restart();
		var binding = await sdk.SetAiModelBindingAsync(Feature, new(connection.Id, 0,
			connection.Kind == "ApiKey" ? connection.Version : null), token);
		var assignmentMs = watch.ElapsedMilliseconds;
		Assert.Equal(connection.Id, binding.ConnectionId);
		Assert.False(binding.IsBlocked);

		watch.Restart();
		var draft = await sdk.CreateModelingDraftAsync(Description, token);
		var draftMs = watch.ElapsedMilliseconds;
		var parser = scope.ServiceProvider.GetRequiredService<IBpmnParser>();
		var nodes = await CountFlowNodesAsync(parser, draft.BpmnXml, token);
		Assert.True(nodes >= 5, "Der Entwurf enthält weniger als fünf BPMN-Prozessknoten.");
		var used = await sdk.GetAiModelConnectionAsync(connection.Id, token);
		Assert.NotNull(used.LastUsedAt);
		output.WriteLine(string.Create(CultureInfo.InvariantCulture,
			$"Anbieter={provider} Modell={JsonSerializer.Serialize(request.Model)} RegistrierungMs={registrationMs} ProbeMs={probeMs} AnbieterprobeMs={probe.LatencyMs} ZuordnungMs={assignmentMs} EntwurfMs={draftMs} Prozessknoten={nodes}"));
	}

	private static async Task<int> CountFlowNodesAsync(IBpmnParser parser, string? xml, CancellationToken token)
	{
		Assert.False(string.IsNullOrWhiteSpace(xml), "Der Anbieter hat keinen gültigen BPMN-Entwurf erzeugt.");
		var bpmn = await parser.ParseAsync(xml, token);
		return (bpmn.Events?.Count ?? 0) + (bpmn.Tasks?.Count ?? 0) + (bpmn.Gateways?.Count ?? 0) + (bpmn.Subprocesses?.Count ?? 0);
	}

	private static AiModelConnectionWrite CreateRequest(string provider)
	{
		var model = Environment.GetEnvironmentVariable(Prefix + "MODEL");
		Assert.SkipUnless(!string.IsNullOrWhiteSpace(model), "Eine Modellkennung mit VERTEXBPMN_AI_MODELS_LIVE_MODEL angeben.");
		if (provider == "ollama")
		{
			var source = Environment.GetEnvironmentVariable(Prefix + "OLLAMA_ENDPOINT") ?? "http://127.0.0.1:11434/";
			Assert.True(Uri.TryCreate(source, UriKind.Absolute, out var address) && address.IsLoopback && address.Scheme is "http" or "https" &&
				address.UserInfo.Length == 0 && address.Query.Length == 0 && address.Fragment.Length == 0, "Für Ollama ist eine lokale Loopback-Adresse erforderlich.");
			return new(provider, "LocalEndpoint", "ollama", address.AbsoluteUri, model, TimeoutSeconds: 60);
		}

		var key = Environment.GetEnvironmentVariable(Prefix + "API_KEY");
		Assert.SkipUnless(!string.IsNullOrWhiteSpace(key), "Für den gewählten Cloud-Anbieter VERTEXBPMN_AI_MODELS_LIVE_API_KEY im Testprozess bereitstellen.");
		var containsSecret = model.Contains(key.Trim(), StringComparison.Ordinal);
		Assert.False(containsSecret, "Modellkennung und Zugangsdaten müssen getrennt angegeben werden.");
		return provider switch
		{
			"openai" => new(provider, "ApiKey", "openai-chat", "https://api.openai.com/v1/", model, TimeoutSeconds: 60, ApiKey: key),
			"anthropic" => new(provider, "ApiKey", "anthropic-messages", "https://api.anthropic.com/v1/", model, TimeoutSeconds: 60, ApiKey: key),
			_ => throw new InvalidOperationException("Unbekannter Live-Anbieter.")
		};
	}

	private sealed class LiveHost(string registryConnection) : CustomWebApplicationFactory
	{
		protected override void ConfigureWebHost(IWebHostBuilder builder)
		{
			base.ConfigureWebHost(builder);
			// The base fixture owns five databases. Startup also migrates the dependency registry.
			builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
			{
				["ConnectionStrings:DependencyRegistry"] = registryConnection,
				["DependencyRegistry:Provider"] = "Sqlite",
				["ConnectionStrings:Bpmn_Test"] = "Data Source=:memory:",
				["ConnectionStrings:Tenants_Test"] = "Data Source=:memory:",
				["ConnectionStrings:Simulation_Test"] = "Data Source=:memory:",
				["ConnectionStrings:ProcessMiningEvents_Test"] = "Data Source=:memory:",
				["ConnectionStrings:Decision_Test"] = "Data Source=:memory:",
				["DataProtection:Provider"] = string.Empty
			}));
			builder.ConfigureServices(services =>
			{
				services.AddLogging(logging => logging.ClearProviders());
				services.AddDataProtection().UseEphemeralDataProtectionProvider();
				services.PostConfigure<ModelingOptions>(options =>
				{
					// A missing binding must fail even when the machine has a legacy Ollama configuration.
					options.Model = string.Empty;
					options.GenerationTimeout = TimeSpan.FromSeconds(60);
				});
			});
		}
	}
}
