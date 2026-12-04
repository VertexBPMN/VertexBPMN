using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using VertexBPMN.Application.Connectors;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Engine;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.Modeling;

internal sealed class RegistryModelingClientHost : IAsyncDisposable
{
	private const string TestCredential = "credential-for-cloud";
	private readonly SqliteConnection _keepAlive = new($"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False");
	private readonly ServiceProvider _services;
	private readonly AsyncServiceScope _request;
	internal const string Tenant = "werkstatt";
	internal OllamaGoldenRequestTests.GoldenRequestHandler Legacy { get; }
	internal ConcurrentQueue<string> RegisteredModels { get; } = new();
	internal HttpStatusCode ProviderStatus { get; set; } = HttpStatusCode.OK;
	internal Mock<ICredentialService> Credentials { get; } = new(MockBehavior.Strict);
	internal IModelingLlmClient Client => _request.ServiceProvider.GetRequiredService<IModelingLlmClient>();
	internal ModelingLlmScope Scope => _request.ServiceProvider.GetRequiredService<ModelingLlmScope>();
	internal BpmnDbContext Database => _request.ServiceProvider.GetRequiredService<BpmnDbContext>();

	private RegistryModelingClientHost(string fixture, bool includeRegistry)
	{
		Legacy = new OllamaGoldenRequestTests.GoldenRequestHandler(fixture);
		var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
		{
			["AiModeling:Model"] = "fixture"
		}).Build();
		var services = new ServiceCollection();
		services.AddLogging();
		services.AddSingleton<IConfiguration>(config);
		if (includeRegistry)
		{
			services.AddDbContext<BpmnDbContext>(options => options.UseSqlite(_keepAlive.ConnectionString));
			services.AddSingleton(Credentials.Object);
		}
		var network = new Mock<IConnectorNetworkTransport>(MockBehavior.Strict);
		network.Setup(n => n.ResolveAsync("api.example.test", It.IsAny<CancellationToken>())).ReturnsAsync([IPAddress.Parse("93.184.216.34")]);
		services.AddSingleton(network.Object);
		services.AddEngineServices(config);
		services.AddHttpClient(nameof(IModelingLlmClient)).ConfigurePrimaryHttpMessageHandler(() => Legacy);
		services.AddKeyedSingleton<HttpClient>("LocalEndpoint", (_, _) => new HttpClient(new ProviderHandler(this)));
		services.AddKeyedSingleton<HttpClient>("ApiKey", (_, _) => new HttpClient(new ProviderHandler(this)));
		_services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
		_request = _services.CreateAsyncScope();
	}

	internal static RegistryModelingClientHost WithoutRegistry(string fixture) => new(fixture, includeRegistry: false);

	internal static async Task<RegistryModelingClientHost> WithRegistryAsync(bool enabled, string fixture = "complete.json")
	{
		var host = new RegistryModelingClientHost(fixture, includeRegistry: true);
		try
		{
			var token = TestContext.Current.CancellationToken;
			await host._keepAlive.OpenAsync(token);
			await host.Database.Database.EnsureCreatedAsync(token);
			await host.Database.FeatureFlags.Where(f => f.Name == "ai-models").ExecuteUpdateAsync(s => s.SetProperty(f => f.Enabled, enabled), token);
			return host;
		}
		catch
		{
			await host.DisposeAsync();
			throw;
		}
	}

	internal async Task<Guid> BindAsync(string tenantId, string feature, string model, string kind = "LocalEndpoint")
	{
		var cloud = kind == "ApiKey";
		var connection = new AiModelConnection
		{
			TenantId = tenantId,
			Name = model,
			Model = model,
			Kind = kind,
			Protocol = cloud ? "openai-chat" : "ollama",
			BaseUrl = cloud ? "https://api.example.test/v1/" : "http://127.0.0.1:8412/",
			CredentialId = cloud ? TestCredential : null
		};
		var token = TestContext.Current.CancellationToken;
		Database.AiModelConnections.Add(connection);
		await Database.SaveChangesAsync(token);
		await Policy.StageBindingAsync(tenantId, feature, connection.Id, "admin", cloud ? connection.Version : null, token);
		await Database.SaveChangesAsync(token);
		if (cloud)
		{
			var metadata = new CredentialMetadata(TestCredential, tenantId, "Cloud", AiModelProviderClient.CredentialType, null,
				[AiModelProviderClient.SecretKey], DateTime.UnixEpoch, DateTime.UnixEpoch, null);
			Credentials.Setup(c => c.GetAsync(tenantId, TestCredential, It.IsAny<CancellationToken>())).ReturnsAsync(metadata);
			Credentials.Setup(c => c.ResolveSecretAsync(tenantId, TestCredential, AiModelProviderClient.SecretKey, It.IsAny<CancellationToken>()))
				.ReturnsAsync("fixture-key");
		}
		return connection.Id;
	}

	internal AiModelUsagePolicy Policy => _request.ServiceProvider.GetRequiredService<AiModelUsagePolicy>();
	internal AsyncServiceScope CreateRequest() => _services.CreateAsyncScope();

	public async ValueTask DisposeAsync()
	{
		await _request.DisposeAsync();
		await _services.DisposeAsync();
		await _keepAlive.DisposeAsync();
		Legacy.Dispose();
	}

	private sealed class ProviderHandler(RegistryModelingClientHost host) : HttpMessageHandler
	{
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			using var body = await request.Content!.ReadFromJsonAsync<JsonDocument>(cancellationToken);
			var model = body!.RootElement.GetProperty("model").GetString()!;
			host.RegisteredModels.Enqueue(model);
			var text = JsonSerializer.Serialize(new { model });
			HttpContent reply = request.RequestUri!.AbsolutePath switch
			{
				"/api/chat" => JsonContent.Create(new { done = true, message = new { role = "assistant", content = text } }),
				"/v1/chat/completions" => JsonContent.Create(new { choices = new[] { new { message = new { role = "assistant", content = text } } } }),
				_ => throw new InvalidOperationException("Unerwarteter Adapterpfad.")
			};
			return new HttpResponseMessage(host.ProviderStatus) { Content = reply };
		}
	}
}
