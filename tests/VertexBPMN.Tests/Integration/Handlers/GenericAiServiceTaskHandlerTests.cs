using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using VertexBPMN.Application.Configuration;
using VertexBPMN.Application.Handlers;
using VertexBPMN.Domain.Exceptions;

namespace VertexBPMN.Tests.Integration.Handlers;

public sealed class GenericAiServiceTaskHandlerTests
{
	[Theory]
	[InlineData("openai")]
	[InlineData("anthropic")]
	[InlineData("gemini")]
	[InlineData("cohere")]
	[InlineData("huggingface")]
	[InlineData("ollama")]
	[InlineData("local")]
	[InlineData("custom")]
	public async Task ConfiguredChatReturnsTheProviderResponse(string provider)
	{
		var ct = TestContext.Current.CancellationToken;
		var expected = Guid.NewGuid().ToString("N");
		var keyName = $"VERTEX_TEST_{Guid.NewGuid():N}";
		Environment.SetEnvironmentVariable(keyName, "local-fixture");
		try
		{
			var builder = WebApplication.CreateSlimBuilder();
			builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
			await using var host = builder.Build();
			host.MapPost("/chat", async (HttpContext context) =>
			{
				var payload = await context.Request.ReadFromJsonAsync<JsonElement>(context.RequestAborted);
				Assert.Contains("test prompt", payload.GetRawText(), StringComparison.Ordinal);
				return Results.Json(WireReply(provider, expected));
			});
			await host.StartAsync(ct);
			using var client = new HttpClient();
			var handler = NewHandler(client, provider, host.Urls.Single() + "/chat", keyName);
			var variables = new Dictionary<string, object>(StringComparer.Ordinal);
			var attributes = new Dictionary<string, string>(StringComparer.Ordinal) { ["ai:model"] = "test-model", ["ai:prompt"] = "test prompt", ["ai:resultVariable"] = "answer" };
			await handler.ForProvider(provider).ExecuteAsync(attributes, variables, ct);
			Assert.Equal(expected, variables["answer"]);
		}
		finally
		{
			Environment.SetEnvironmentVariable(keyName, null);
		}
	}

	private static object WireReply(string provider, string expected) => provider switch
	{
		"cohere" => new { message = new { content = new[] { new { type = "text", text = expected } } } },
		"ollama" => new { done = true, message = new { content = expected } },
		"anthropic" => new { content = new[] { new { text = expected } } },
		"gemini" => new { candidates = new[] { new { content = new { parts = new[] { new { text = expected } } } } } },
		_ => new { choices = new[] { new { message = new { content = expected } } } }
	};

	[Fact]
	public async Task MissingConfigurationCannotProduceAResult()
	{
		using var client = new HttpClient();
		var handler = new GenericAiServiceTaskHandler(new AIServiceTaskHandler(NullLogger<AIServiceTaskHandler>.Instance, client));
		var variables = new Dictionary<string, object>(StringComparer.Ordinal);
		await Assert.ThrowsAsync<ServiceTaskExecutionException>(() => handler.ForProvider("custom").ExecuteAsync(
			new Dictionary<string, string>(StringComparer.Ordinal), variables, TestContext.Current.CancellationToken));
		Assert.False(variables.ContainsKey("aiResult"));
	}

	[Theory]
	[InlineData("status")]
	[InlineData("timeout")]
	[InlineData("cancel")]
	public async Task FailedOrInterruptedProviderRequestsHaveNoResult(string mode)
	{
		var ct = TestContext.Current.CancellationToken;
		using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
		var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var transport = new FailureHandler(mode, entered);
		using var client = new HttpClient(transport);
		var handler = NewHandler(client, "local", "http://localhost/chat", null);
		var variables = new Dictionary<string, object>(StringComparer.Ordinal);
		var attributes = new Dictionary<string, string>(StringComparer.Ordinal) { ["ai:provider"] = "local", ["ai:model"] = "test-model",
			["ai:retryCount"] = "0", ["ai:timeout"] = mode == "timeout" ? "1" : "10" };
		var executing = handler.ExecuteAsync(attributes, variables, cancel.Token);
		await entered.Task.WaitAsync(ct);
		if (mode == "cancel")
		{
			await cancel.CancelAsync();
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executing);
		}
		else
		{
			await Assert.ThrowsAsync<ServiceTaskExecutionException>(() => executing);
		}
		Assert.False(variables.ContainsKey("aiResult"));
	}

	private static GenericAiServiceTaskHandler NewHandler(HttpClient client, string provider, string url, string? keyName)
	{
		var options = new DependencyOptions();
		options.Ai.Models[provider] = new AiModelOptions { Provider = provider, Model = "test-model", Endpoint = url, ApiKeyEnvironmentVariable = keyName };
		return new GenericAiServiceTaskHandler(new AIServiceTaskHandler(NullLogger<AIServiceTaskHandler>.Instance, client, dependencyOptions: options));
	}

	private sealed class FailureHandler(string mode, TaskCompletionSource entered) : HttpMessageHandler
	{
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			entered.TrySetResult();
			if (mode != "status")
			{
				await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
			}
			return new HttpResponseMessage(HttpStatusCode.BadRequest);
		}
	}
}
