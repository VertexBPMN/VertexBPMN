using System.Net;
using Microsoft.EntityFrameworkCore;
using Moq;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Infrastructure.AiModels;

namespace VertexBPMN.Tests.Modeling;

public sealed partial class AiModelProviderClientTests
{
	[Theory]
	[InlineData(Ollama, """{"done":false,"message":{"content":"partial"}}""")]
	[InlineData(Ollama, """{"done":true,"message":{"tool_calls":[{}],"content":"ignore"}}""")]
	[InlineData(Ollama, """{"error":"bad","done":true,"message":{"content":"ignore"}}""")]
	[InlineData(OpenAi, "[]")]
	[InlineData(OpenAi, """{"choices":[]}""")]
	[InlineData(OpenAi, """{"choices":[{"message":null}]}""")]
	[InlineData(OpenAi, """{"choices":[{"message":{"role":"user","content":"ignore"}}]}""")]
	[InlineData(OpenAi, """{"choices":[{"message":{"content":"ignore","refusal":"denied"}}]}""")]
	[InlineData(OpenAi, """{"choices":[{"message":{"content":"ignore","function_call":{}}}]}""")]
	[InlineData(OpenAi, """{"choices":[{"message":{"content":"ignore","tool_calls":[{}]}}]}""")]
	[InlineData(OpenAi, """{"choices":[{"finish_reason":"length","message":{"content":"partial"}}]}""")]
	[InlineData(OpenAi, """{"choices":[{"message":{"content":" "}}]}""")]
	[InlineData(Anthropic, """{"type":"error","content":[{"type":"text","text":"ignore"}]}""")]
	[InlineData(Anthropic, """{"role":"user","content":[{"type":"text","text":"ignore"}]}""")]
	[InlineData(Anthropic, """{"content":"invalid"}""")]
	[InlineData(Anthropic, """{"content":[{"type":"tool_use"}]}""")]
	[InlineData(Anthropic, """{"content":[{"type":"text"}]}""")]
	[InlineData(Anthropic, """{"content":[{"type":"thinking"}]}""")]
	[InlineData(Anthropic, """{"stop_reason":"max_tokens","content":[{"type":"text","text":"partial"}]}""")]
	public async Task RejectsIncompleteNonTextAndErrorRepliesAsync(string protocol, string body)
	{
		using var exchange = new Exchange((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, body)));
		using var http = new HttpClient(exchange);
		var error = await Assert.ThrowsAsync<AiModelProviderException>(() =>
			Adapter(Connection(protocol), http).CompleteAsync(Instructions, Description, Token));
		Assert.Equal(AiModelProviderFailure.InvalidResponse, error.Failure);
		Assert.Equal(1, exchange.Calls);
	}

	[Theory]
	[InlineData(Ollama, """{"done":true,"message":{"tool_calls":[],"content":"ok"}}""")]
	[InlineData(OpenAi, """{"choices":[{"message":{"role":"assistant","content":"ok","refusal":null,"tool_calls":[]}}]}""")]
	[InlineData(Anthropic, """{"type":"message","role":"assistant","stop_reason":"stop_sequence","content":[{"type":"thinking","thinking":"hidden"},{"type":"text","text":"o"},{"type":"redacted_thinking","data":"hidden"},{"type":"text","text":"k"}]}""")]
	public async Task ReturnsOnlyVisibleAssistantTextAsync(string protocol, string body)
	{
		using var exchange = new Exchange((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, body)));
		using var http = new HttpClient(exchange);
		Assert.Equal("ok", await Adapter(Connection(protocol), http).CompleteAsync(Instructions, Description, Token));
		Assert.Equal(1, exchange.Calls);
	}

	[Theory]
	[InlineData(OpenAi, """{"choices":[{"finish_reason":"length","message":{"role":"assistant","content":""}}]}""")]
	[InlineData(Anthropic, """{"type":"message","role":"assistant","stop_reason":"max_tokens","content":[]}""")]
	public async Task ProbeAcceptsAValidOneTokenCompletionWithoutVisibleTextAsync(string protocol, string body)
	{
		using var exchange = new Exchange((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, body)));
		using var http = new HttpClient(exchange);
		await Adapter(Connection(protocol), http).ProbeAsync(Token);
		Assert.Equal(1, exchange.Calls);
	}

	[Theory]
	[InlineData("model", AiModelProviderFailure.ModelNotFound)]
	[InlineData("timeout", AiModelProviderFailure.Timeout)]
	[InlineData("url", AiModelProviderFailure.Network)]
	[InlineData("credential-id", AiModelProviderFailure.Authentication)]
	[InlineData("secret", AiModelProviderFailure.Authentication)]
	[InlineData("storage-concurrency", AiModelProviderFailure.Authentication)]
	[InlineData("storage-unavailable", AiModelProviderFailure.ProviderError)]
	public async Task MissingConfigurationAndCredentialFailuresPreventTransmissionAsync(string scenario, AiModelProviderFailure expected)
	{
		var connection = Connection(OpenAi);
		var options = new ModelingOptions();
		var credentials = Credentials(() => string.Empty);
		switch (scenario)
		{
			case "model":
				connection.Model = string.Empty;
				break;
			case "timeout":
				options.GenerationTimeout = TimeSpan.Zero;
				break;
			case "url":
				connection.BaseUrl = "relative-url";
				break;
			case "credential-id":
				connection.CredentialId = null;
				break;
			case "storage-concurrency":
				credentials.Setup(service => service.ResolveSecretAsync(Tenant, CredentialId, "apiKey", It.IsAny<CancellationToken>()))
					.ThrowsAsync(new DbUpdateConcurrencyException("synthetic concurrency diagnostic"));
				break;
			case "storage-unavailable":
				credentials.Setup(service => service.ResolveSecretAsync(Tenant, CredentialId, "apiKey", It.IsAny<CancellationToken>()))
					.ThrowsAsync(new DbUpdateException("synthetic storage diagnostic"));
				break;
			case "secret":
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(scenario));
		}
		using var exchange = new Exchange((_, _) => throw new InvalidOperationException("Unerwarteter HTTP-Aufruf."));
		using var http = new HttpClient(exchange);
		var error = await Assert.ThrowsAsync<AiModelProviderException>(() =>
			Adapter(connection, http, credentials.Object, options).CompleteAsync(Instructions, Description, Token));
		Assert.Equal(expected, error.Failure);
		Assert.Null(error.InnerException);
		Assert.Equal(0, exchange.Calls);
	}
}
