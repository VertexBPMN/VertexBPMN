using System.Net;
using System.Text.Json;
using Moq;

namespace VertexBPMN.Tests.Modeling;

public sealed partial class AiModelProviderClientTests
{
	private static readonly string[] UnsupportedGpt62Parameters = ["temperature", "top_p", "logprobs", "top_logprobs"];

	[Theory]
	[InlineData(Ollama, "http://127.0.0.1:11434/api/chat")]
	[InlineData(OpenAi, "https://api.openai.com/v1/chat/completions")]
	[InlineData(Anthropic, "https://api.anthropic.com/v1/messages")]
	public async Task SendsProtocolSpecificRequestAndReadsAssistantTextAsync(string protocol, string expectedAddress)
	{
		var connection = Connection(protocol);
		var key = Guid.NewGuid().ToString("N");
		var credentials = Credentials(() => key);
		using var exchange = new Exchange(async (request, token) =>
		{
			Assert.Equal(HttpMethod.Post, request.Method);
			Assert.Equal(expectedAddress, request.RequestUri!.AbsoluteUri);
			Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
			var body = await request.Content.ReadAsStringAsync(token);
			Assert.False(body.Contains(key, StringComparison.Ordinal));
			if (protocol == Ollama)
			{
				Assert.Null(request.Headers.Authorization);
			}
			else
			{
				Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
				AssertMatchingSecret(key, request.Headers.Authorization?.Parameter);
			}
			Assert.DoesNotContain(request.Headers.Where(header => header.Key != "Authorization"),
				header => header.Value.Any(value => value.Contains(key, StringComparison.Ordinal)));
			using var json = JsonDocument.Parse(body);
			var root = json.RootElement;
			Assert.Equal(connection.Model, root.GetProperty("model").GetString());
			var messages = root.GetProperty("messages");
			if (protocol == Anthropic)
			{
				Assert.Equal("2026-10-21", Assert.Single(request.Headers.GetValues("anthropic-version")));
				Assert.Equal(Instructions, root.GetProperty("system").GetString());
				Assert.True(root.GetProperty("max_tokens").GetInt32() > 0);
				Assert.Equal(1, messages.GetArrayLength());
			}
			else
			{
				Assert.Equal(2, messages.GetArrayLength());
				Assert.Equal("system", messages[0].GetProperty("role").GetString());
				Assert.Equal(Instructions, messages[0].GetProperty("content").GetString());
			}
			var user = messages[messages.GetArrayLength() - 1];
			Assert.Equal("user", user.GetProperty("role").GetString());
			Assert.Equal(Description, user.GetProperty("content").GetString());
			return Reply(HttpStatusCode.OK, SuccessBody(protocol, "synthetic reply"));
		});
		using var http = new HttpClient(exchange);
		var adapter = Adapter(connection, http, credentials.Object);
		Assert.Equal(connection.Model, adapter.ModelVersion);
		Assert.Equal("synthetic reply", await adapter.CompleteAsync(Instructions, Description, Token));
		Assert.Equal(1, exchange.Calls);
		var calls = protocol == Ollama ? Times.Never() : Times.Once();
		credentials.Verify(service => service.ResolveSecretAsync(Tenant, CredentialId, "apiKey", It.IsAny<CancellationToken>()), calls);
	}

	[Theory]
	[InlineData("gpt-6.2-astra", "medium")]
	[InlineData("gpt-6.2-sol", null)]
	[InlineData("gpt-6.2-astra", "high")]
	public async Task Gpt62OmitsUnsupportedSamplingParametersAndSendsOnlyConfiguredEffortAsync(string model, string? effort)
	{
		var connection = Connection(OpenAi);
		connection.Model = model;
		connection.ReasoningEffort = effort;
		using var exchange = new Exchange(async (request, token) =>
		{
			using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
			foreach (var parameter in UnsupportedGpt62Parameters)
			{
				Assert.False(json.RootElement.TryGetProperty(parameter, out _));
			}
			Assert.Equal(effort is not null, json.RootElement.TryGetProperty("reasoning_effort", out var reasoning));
			if (effort is not null)
			{
				Assert.Equal(effort, reasoning.GetString());
			}
			return Reply(HttpStatusCode.OK, SuccessBody(OpenAi, "ok"));
		});
		using var http = new HttpClient(exchange);
		Assert.Equal("ok", await Adapter(connection, http).CompleteAsync(Instructions, Description, Token));
	}

	[Theory]
	[InlineData(Ollama, "http://127.0.0.1:11434/", "fixture", "format")]
	[InlineData(OpenAi, "https://api.openai.com/v1/", "gpt-6.2-astra", "response_format")]
	[InlineData(OpenAi, "https://api.openai.com/v1/", "unknown-model", null)]
	[InlineData(OpenAi, "https://compatible.example/v1/", "gpt-6.2-astra", null)]
	[InlineData(Anthropic, "https://api.anthropic.com/v1/", "fixture", null)]
	public async Task StructuredCompletionUsesOnlyDocumentedJsonModesAsync(string protocol, string providerAddress, string model, string? parameter)
	{
		var connection = Connection(protocol);
		connection.BaseUrl = providerAddress;
		connection.Model = model;
		using var exchange = new Exchange(async (request, token) =>
		{
			using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
			Assert.Equal(parameter == "format", json.RootElement.TryGetProperty("format", out var format));
			Assert.Equal(parameter == "response_format", json.RootElement.TryGetProperty("response_format", out var responseFormat));
			Assert.False(json.RootElement.TryGetProperty("output_config", out _));
			if (parameter == "format")
			{
				Assert.Equal("json", format.GetString());
			}
			if (parameter == "response_format")
			{
				Assert.Equal("json_object", responseFormat.GetProperty("type").GetString());
			}
			return Reply(HttpStatusCode.OK, SuccessBody(protocol, "{}"));
		});
		using var http = new HttpClient(exchange);
		Assert.Equal("{}", await Adapter(connection, http).CompleteJsonAsync(Instructions, Description, Token));
	}

	[Theory]
	[InlineData(Ollama, "LocalEndpoint", "num_predict")]
	[InlineData(OpenAi, "ApiKey", "max_completion_tokens")]
	[InlineData(OpenAi, "LocalEndpoint", "max_tokens")]
	[InlineData(Anthropic, "ApiKey", "max_tokens")]
	public async Task ProbeUsesOneSyntheticUserMessageAndOneTokenAsync(string protocol, string kind, string tokenParameter)
	{
		var connection = Connection(protocol);
		connection.Kind = kind;
		if (kind == "LocalEndpoint")
		{
			connection.BaseUrl = "http://127.0.0.1:8080/v1/";
			connection.CredentialId = null;
		}
		using var exchange = new Exchange(async (request, token) =>
		{
			using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
			var root = json.RootElement;
			Assert.False(root.TryGetProperty("system", out _));
			var message = Assert.Single(root.GetProperty("messages").EnumerateArray());
			Assert.Equal("user", message.GetProperty("role").GetString());
			Assert.Equal("OK", message.GetProperty("content").GetString());
			var limits = protocol == Ollama ? root.GetProperty("options") : root;
			Assert.Equal(1, limits.GetProperty(tokenParameter).GetInt32());
			return Reply(HttpStatusCode.OK, SuccessBody(protocol, "OK"));
		});
		using var http = new HttpClient(exchange);
		await Adapter(connection, http).ProbeAsync(Token);
		Assert.Equal(1, exchange.Calls);
	}
}
