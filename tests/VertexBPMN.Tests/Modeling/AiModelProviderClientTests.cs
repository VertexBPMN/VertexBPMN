using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Moq;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.AiModels;

namespace VertexBPMN.Tests.Modeling;

public sealed partial class AiModelProviderClientTests
{
	private const string Ollama = "ollama";
	private const string OpenAi = "openai-chat";
	private const string Anthropic = "anthropic-messages";
	private const string Tenant = "test-tenant";
	private const string CredentialId = "test-credential";
	private const string Instructions = "Erzeuge einen JSON-Entwurf.";
	private const string Description = "Synthetische Modellbeschreibung";
	private static CancellationToken Token => TestContext.Current.CancellationToken;
	public static TheoryData<string> Protocols => new(Ollama, OpenAi, Anthropic);

	private static AiModelConnection Connection(string protocol) => new()
	{
		TenantId = Tenant,
		Protocol = protocol,
		Kind = protocol == Ollama ? "LocalEndpoint" : "ApiKey",
		Model = protocol == OpenAi ? "gpt-6.2-astra" : "fixture",
		BaseUrl = protocol switch
		{
			Ollama => "http://127.0.0.1:11434/",
			OpenAi => "https://api.openai.com/v1/",
			Anthropic => "https://api.anthropic.com/v1/",
			_ => throw new ArgumentOutOfRangeException(nameof(protocol))
		},
		CredentialId = protocol == Ollama ? null : CredentialId
	};

	private static Mock<ICredentialService> Credentials(Func<string> readKey)
	{
		var credentials = new Mock<ICredentialService>(MockBehavior.Strict);
		var metadata = new CredentialMetadata(CredentialId, Tenant, "Testschlüssel", "ai-model-api-key", null,
			["apiKey"], DateTime.UnixEpoch, DateTime.UnixEpoch, null);
		credentials.Setup(service => service.GetAsync(Tenant, CredentialId, It.IsAny<CancellationToken>())).ReturnsAsync(metadata);
		credentials.Setup(service => service.ResolveSecretAsync(Tenant, CredentialId, "apiKey", It.IsAny<CancellationToken>())).ReturnsAsync(readKey);
		return credentials;
	}

	private static AiModelProviderClient Adapter(AiModelConnection connection, HttpClient http,
		ICredentialService? credentials = null, ModelingOptions? options = null, TimeProvider? clock = null) =>
		new(connection, http, credentials ?? Credentials(() => "unit-test-key").Object,
			Options.Create(options ?? new ModelingOptions()), clock ?? TimeProvider.System);

	private static HttpResponseMessage Reply(HttpStatusCode code, string content) => new(code)
	{
		Content = new StringContent(content, Encoding.UTF8, "application/json")
	};

	private static string SuccessBody(string protocol, string text) => protocol switch
	{
		Ollama => JsonSerializer.Serialize(new { done = true, message = new { content = text } }),
		OpenAi => JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "stop", message = new { content = text } } } }),
		Anthropic => JsonSerializer.Serialize(new { stop_reason = "end_turn", content = new[] { new { type = "text", text } } }),
		_ => throw new ArgumentOutOfRangeException(nameof(protocol))
	};

	private sealed class Exchange(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
	{
		internal int Calls { get; private set; }

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Calls++;
			return send(request, cancellationToken);
		}
	}
}
