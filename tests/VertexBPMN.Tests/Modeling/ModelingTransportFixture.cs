using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using VertexBPMN.Api.Security;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Sdk;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Modeling;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public xUnit fixture.")]
public sealed class ModelingTransportFixture : IAsyncLifetime
{
	private const string Issuer = "https://modeling-issuer.test";
	private const string Audience = "vertexbpmn-api";
	private readonly string _key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
	private readonly SwaggerApi _api = new();
	private WebApplication? _mcp;
	internal Uri McpEndpoint => new(new Uri(_mcp!.Urls.Single()), "mcp");
	internal HttpClient Backend { get; private set; } = null!;
	internal AsyncServiceScope CreateScope() => _api.Services.CreateAsyncScope();

	public async ValueTask InitializeAsync()
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
		builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
		builder.Configuration["Jwt:Issuer"] = Issuer;
		builder.Configuration["Jwt:Audience"] = Audience;
		builder.Configuration["Jwt:SecretKey"] = _key;
		_api.WithTestServices(services =>
		{
			services.AddProductionSecurity(builder.Configuration);
			services.AddSingleton<IModelingLlmClient, InvoiceClient>();
			services.PostConfigure<ModelingOptions>(o => o.GenerationsPerHour = 200);
		});
		_api.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
		Backend = _api.CreateClient();
		await SetFlagAsync(true);
		builder.Configuration["Mcp:RuntimeApiBaseUrl"] = Backend.BaseAddress!.AbsoluteUri;
		_mcp = McpModeling.Program.BuildApplication(builder);
		await _mcp.StartAsync(TestContext.Current.CancellationToken);
	}

	internal async Task SetFlagAsync(bool enabled)
	{
		await using var scope = _api.Services.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
		await db.FeatureFlags.Where(f => f.Name == "ai-modeling")
			.ExecuteUpdateAsync(set => set.SetProperty(f => f.Enabled, enabled), TestContext.Current.CancellationToken);
	}

	internal VertexBpmnClient Sdk(string role = "ProcessManager", string tenant = "modeling-a", string subject = "operator") =>
		new(Backend, new VertexBpmnClientOptions { BearerToken = Token(role, tenant, subject) });

	internal string Token(string role, string tenant = "modeling-a", string subject = "operator") =>
		new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
		{
			Issuer = Issuer,
			Audience = Audience,
			Expires = DateTime.UtcNow.AddMinutes(10),
			Claims = new Dictionary<string, object>(StringComparer.Ordinal)
			{
				["sub"] = subject,
				["tenant_id"] = tenant,
				["roles"] = role,
				[ClaimTypes.Role] = role
			},
			SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_key)), SecurityAlgorithms.HmacSha256)
		});

	internal HttpClientTransport Transport(string? role)
	{
		var options = new HttpClientTransportOptions
		{
			Endpoint = McpEndpoint,
			TransportMode = HttpTransportMode.StreamableHttp,
			AdditionalHeaders = role is null ? null : new Dictionary<string, string>(StringComparer.Ordinal)
			{
				["Authorization"] = new AuthenticationHeaderValue("Bearer", Token(role)).ToString()
			}
		};
		return new HttpClientTransport(options);
	}

	public async ValueTask DisposeAsync()
	{
		if (_mcp is not null)
		{
			await _mcp.StopAsync();
			await _mcp.DisposeAsync();
		}
		Backend?.Dispose();
		await _api.DisposeAsync();
	}

	private sealed class SwaggerApi : CustomWebApplicationFactory
	{
		protected override void ConfigureWebHost(IWebHostBuilder builder)
		{
			base.ConfigureWebHost(builder);
			builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
				new Dictionary<string, string?>(StringComparer.Ordinal) { ["Modules:Swagger"] = "true" }));
		}
	}

	private sealed class InvoiceClient : IModelingLlmClient
	{
		public string ModelVersion => "fixture-model-v1";
		public Task<string> CompleteAsync(string systemInstructions, string userData, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			using var data = System.Text.Json.JsonDocument.Parse(userData);
			if (data.RootElement.TryGetProperty("instruction", out var instruction))
			{
				return Task.FromResult(ModelingChangeFixtures.Response(instruction.GetString()!));
			}
			var xml = data.RootElement.GetProperty("description").GetString() switch
			{
				"Serviceaufgabe" => ModelingDraftTestHost.ValidXml.Replace("userTask", "serviceTask", StringComparison.Ordinal),
				"Freigabegrenze" => ModelingChangeFixtures.Invoice,
				_ => ModelingDraftTestHost.ValidXml
			};
			return Task.FromResult(xml);
		}
	}
}
