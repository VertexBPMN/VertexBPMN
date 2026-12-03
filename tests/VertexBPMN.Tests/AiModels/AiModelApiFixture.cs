using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Moq;
using VertexBPMN.Api.Security;
using VertexBPMN.Application.Connectors;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Sdk;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.AiModels;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public xUnit class fixture.")]
public sealed class AiModelApiFixture : IAsyncLifetime
{
	private const string Issuer = "https://registry-issuer.test";
	private const string Audience = "vertexbpmn-api";
	private readonly string _signingKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
	private readonly SwaggerHost _host = new();
	private readonly ConfigurationManager _authConfig = new();
	private readonly RegistryProbe _probe = new();
	internal RegistryTrace Trace { get; } = new();
	internal HttpClient Backend { get; private set; } = null!;
	internal int ProbeCalls => _probe.Calls;
	internal string? LastProbeMessages => _probe.LastMessages;
	internal AsyncServiceScope Scope() => _host.Services.CreateAsyncScope();

	internal static AiModelApiFixture WithTestServices(Action<IServiceCollection> configure)
	{
		var fixture = new AiModelApiFixture();
		fixture._host.WithTestServices(configure);
		return fixture;
	}

	public async ValueTask InitializeAsync()
	{
		_authConfig["Jwt:Issuer"] = Issuer;
		_authConfig["Jwt:Audience"] = Audience;
		_authConfig["Jwt:SecretKey"] = _signingKey;
		var network = new Mock<IConnectorNetworkTransport>(MockBehavior.Strict);
		network.Setup(transport => transport.ResolveAsync("models.example", It.IsAny<CancellationToken>()))
			.ReturnsAsync([IPAddress.Parse("8.8.8.8")]);
		_host.WithTestServices(services =>
		{
			services.AddProductionSecurity(_authConfig);
			services.AddSingleton(network.Object);
			services.AddKeyedSingleton<HttpClient>("ApiKey", (_, _) => new HttpClient(_probe, disposeHandler: false));
			services.AddKeyedSingleton<HttpClient>("LocalEndpoint", (_, _) => new HttpClient(_probe, disposeHandler: false));
			services.AddLogging(builder => builder.ClearProviders().AddProvider(Trace).AddFilter<RegistryTrace>(null, LogLevel.Trace));
		});
		Backend = _host.CreateClient();
		await SetFlagAsync(true);
	}

	internal async Task SetFlagAsync(bool enabled)
	{
		await using var scope = Scope();
		var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
		Assert.Equal(1, await db.FeatureFlags.Where(flag => flag.Name == "ai-models")
			.ExecuteUpdateAsync(setters => setters.SetProperty(flag => flag.Enabled, enabled), TestContext.Current.CancellationToken));
	}

	internal VertexBpmnClient Sdk(string role, string tenant) =>
		new(Backend, new VertexBpmnClientOptions { BearerToken = Bearer(role, tenant) });

	internal async Task<RegistryResponse> SendAsync(HttpMethod method, string path, string role, string? tenant, object? payload = null)
	{
		using var request = new HttpRequestMessage(method, "/api/ai-models/" + path);
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Bearer(role, tenant));
		if (payload is not null)
		{
			request.Content = JsonContent.Create(payload);
		}
		using var response = await Backend.SendAsync(request, TestContext.Current.CancellationToken);
		return new(response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken),
			response.Headers.RetryAfter?.Delta);
	}

	private string Bearer(string role, string? tenant)
	{
		var claims = new Dictionary<string, object>(StringComparer.Ordinal)
		{
			["sub"] = "registry-operator",
			["roles"] = role,
			[ClaimTypes.Role] = role
		};
		if (tenant is not null)
		{
			claims.Add("tenant_id", tenant);
		}
		return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
		{
			Issuer = Issuer,
			Audience = Audience,
			Expires = DateTime.UtcNow.AddMinutes(10),
			Claims = claims,
			SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_signingKey)), SecurityAlgorithms.HmacSha256)
		});
	}

	public async ValueTask DisposeAsync()
	{
		Backend.Dispose();
		await _host.DisposeAsync();
		_probe.Dispose();
		_authConfig.Dispose();
	}

	private sealed class SwaggerHost : CustomWebApplicationFactory
	{
		protected override void ConfigureWebHost(IWebHostBuilder builder)
		{
			base.ConfigureWebHost(builder);
			builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
				new Dictionary<string, string?>(StringComparer.Ordinal) { ["Modules:Swagger"] = "true" }));
		}
	}

	private sealed class RegistryProbe : HttpMessageHandler
	{
		private int _calls;
		internal int Calls => Volatile.Read(ref _calls);
		internal string? LastMessages { get; private set; }

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Interlocked.Increment(ref _calls);
			using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
			LastMessages = json.RootElement.GetProperty("messages").GetRawText();
			var model = json.RootElement.GetProperty("model").GetString();
			var status = model switch
			{
				"auth" => HttpStatusCode.Unauthorized,
				"rate-limit" => HttpStatusCode.TooManyRequests,
				"unknown" => HttpStatusCode.NotFound,
				"server-error" => HttpStatusCode.InternalServerError,
				"network" => throw new HttpRequestException("Simulierter Verbindungsfehler."),
				"timeout" => throw new TaskCanceledException("Simuliertes Zeitlimit."),
				_ => HttpStatusCode.OK
			};
			var body = status != HttpStatusCode.OK ? request.Headers.Authorization?.Parameter ?? "error" : request.RequestUri!.AbsolutePath switch
			{
				"/api/chat" => """{"done":true,"message":{"content":"OK"}}""",
				"/v1/chat/completions" => """{"choices":[{"finish_reason":"stop","message":{"content":"OK"}}]}""",
				_ => """{"content":[{"type":"text","text":"OK"}],"stop_reason":"end_turn"}"""
			};
			var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
			if (status == HttpStatusCode.TooManyRequests)
			{
				response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
			}
			return response;
		}
	}
}
