using System.Net;
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using VertexBPMN.Api.Security;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Integration.Mcp;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "xUnit injects the fixture into the public test constructor.")]
public sealed class McpHostFixture : IAsyncLifetime
{
	private const string Issuer = "https://mcp-issuer.test";
	private const string Audience = "vertexbpmn-api";
	private readonly string _secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
	private readonly CustomWebApplicationFactory _api = new();
	private readonly ConcurrentDictionary<Guid, PendingPoll> _polls = new();
	private WebApplication? _adapter;
	public Uri AdapterUrl { get; private set; } = null!;
	public Uri SocketUrl => new UriBuilder(AdapterUrl) { Scheme = "ws", Path = "/mcp/ws" }.Uri;

	public async ValueTask InitializeAsync()
	{
		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
		builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
		builder.Configuration["Jwt:Issuer"] = Issuer;
		builder.Configuration["Jwt:Audience"] = Audience;
		builder.Configuration["Jwt:SecretKey"] = _secret;
		_api.WithTestServices(services => services.AddProductionSecurity(builder.Configuration));
		_api.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
		using var backend = _api.CreateClient();
		builder.Configuration["Mcp:RuntimeApiBaseUrl"] = backend.BaseAddress!.AbsoluteUri;
		builder.Services.AddHttpClient(nameof(VertexBPMN.McpAdapter.McpServer))
			.AddHttpMessageHandler(() => new PollHandler(_polls));
		_adapter = VertexBPMN.McpAdapter.Program.BuildApplication(builder);
		await _adapter.StartAsync(TestContext.Current.CancellationToken);
		AdapterUrl = new Uri(_adapter.Urls.Single(), UriKind.Absolute);
	}

	public async Task DeployAsync(string key, string tenant, CancellationToken ct)
	{
		using var client = _api.CreateClient();
		client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(tenant, "ProcessManager"));
		var xml = $$"""
			<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:mcp-test">
			  <message id="notify" name="release" />
			  <process id="{{key}}" isExecutable="true">
			    <startEvent id="start"/><intermediateCatchEvent id="wait"><messageEventDefinition messageRef="notify"/></intermediateCatchEvent><endEvent id="end"/>
			    <sequenceFlow id="f1" sourceRef="start" targetRef="wait"/><sequenceFlow id="f2" sourceRef="wait" targetRef="end"/>
			  </process>
			</definitions>
			""";
		using var response = await client.PostAsJsonAsync("api/repository", new { name = key, bpmnXml = xml, tenantId = tenant }, ct);
		response.EnsureSuccessStatusCode();
	}

	private SymmetricSecurityKey SigningKey() => new(Encoding.UTF8.GetBytes(_secret));

	internal PendingPoll ObserveNextPoll(Guid id) => _polls.GetOrAdd(id, static _ => new PendingPoll());

	internal sealed class PendingPoll
	{
		internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
		internal TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
	}

	private sealed class PollHandler(ConcurrentDictionary<Guid, PendingPoll> polls) : DelegatingHandler
	{
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			var uri = request.RequestUri!;
			if (uri.Query.StartsWith("?after=", StringComparison.Ordinal) && uri.Segments.Length >= 2
				&& Guid.TryParse(uri.Segments[^2].AsSpan().TrimEnd('/'), out var id)
				&& polls.TryRemove(id, out var poll))
			{
				poll.Entered.SetResult();
				try
				{
					await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
				}
				finally
				{
					poll.Closed.SetResult();
				}
			}
			return await base.SendAsync(request, cancellationToken);
		}
	}

	public string Token(string tenant, string role, DateTime? expires = null)
	{
		var end = expires ?? DateTime.UtcNow.AddMinutes(5);
		return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
		{
			Issuer = Issuer,
			Audience = Audience,
			NotBefore = end.AddMinutes(-6),
			Expires = end,
			Claims = new Dictionary<string, object>(StringComparer.Ordinal)
			{
				["sub"] = "mcp-test-user", ["tenant_id"] = tenant, ["roles"] = role, [ClaimTypes.Role] = role
			},
			SigningCredentials = new SigningCredentials(SigningKey(), SecurityAlgorithms.HmacSha256)
		});
	}

	public async ValueTask DisposeAsync()
	{
		if (_adapter is not null)
		{
			await _adapter.StopAsync();
			await _adapter.DisposeAsync();
		}
		await _api.DisposeAsync();
	}
}
