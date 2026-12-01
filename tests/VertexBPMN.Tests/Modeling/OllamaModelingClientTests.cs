using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using VertexBPMN.Application.Modeling;

namespace VertexBPMN.Tests.Modeling;

public sealed class OllamaModelingClientTests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task SendsRequestedFormatWithSeparatedMessagesAndNoTools(bool structured)
	{
		using var handler = new Exchange(async (request, token) =>
		{
			Assert.Equal(HttpMethod.Post, request.Method);
			Assert.Equal("/api/chat", request.RequestUri!.AbsolutePath);
			using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
			var root = body.RootElement;
			Assert.Equal("fixture", root.GetProperty("model").GetString());
			Assert.False(root.TryGetProperty("tools", out _));
			if (structured)
			{
				Assert.Equal("json", root.GetProperty("format").GetString());
			}
			else
			{
				Assert.False(root.TryGetProperty("format", out _));
			}
			Assert.False(root.GetProperty("stream").GetBoolean());
			var messages = root.GetProperty("messages");
			Assert.Equal(2, messages.GetArrayLength());
			Assert.Equal("system", messages[0].GetProperty("role").GetString());
			Assert.Equal("Regeln", messages[0].GetProperty("content").GetString());
			Assert.Equal("user", messages[1].GetProperty("role").GetString());
			Assert.Equal("Daten", messages[1].GetProperty("content").GetString());
			return Reply("""{"done":true,"message":{"role":"assistant","content":"<definitions/>","tool_calls":[]}}""");
		});
		using var http = new HttpClient(handler);
		var client = new OllamaModelingClient(http, Options.Create(new ModelingOptions { Model = "fixture" }));
		var result = structured ? await client.CompleteJsonAsync("Regeln", "Daten", TestContext.Current.CancellationToken)
			: await client.CompleteAsync("Regeln", "Daten", TestContext.Current.CancellationToken);
		Assert.Equal("<definitions/>", result);
		Assert.Equal(1, handler.Calls);
	}

	[Theory]
	[InlineData("""{"done":false,"message":{"content":"partial"}}""")]
	[InlineData("""{"done":true,"message":{"content":"x","tool_calls":[{}]}}""")]
	[InlineData("""{"done":true,"message":{"content":42}}""")]
	[InlineData("""{"done":true}""")]
	[InlineData("invalid-json")]
	public async Task InvalidProviderRepliesYieldSafeFailure(string json)
	{
		using var handler = new Exchange((_, _) => Task.FromResult(Reply(json)));
		using var http = new HttpClient(handler);
		var client = new OllamaModelingClient(http, Options.Create(new ModelingOptions { Model = "fixture" }));
		var exception = await Assert.ThrowsAsync<ModelingProviderException>(() => client.CompleteAsync("rules", "synthetic-canary", TestContext.Current.CancellationToken));
		Assert.Null(exception.InnerException);
		Assert.DoesNotContain("synthetic-canary", exception.Message, StringComparison.Ordinal);
		Assert.Equal(1, handler.Calls);
	}

	[Theory]
	[InlineData("https://external.invalid/", "fixture")]
	[InlineData("http://127.0.0.1:11434/", "")]
	public async Task MissingLocalConfigurationPreventsTransmission(string endpoint, string model)
	{
		using var handler = new Exchange((_, _) => throw new InvalidOperationException("Unexpected HTTP request."));
		using var http = new HttpClient(handler);
		var client = new OllamaModelingClient(http, Options.Create(new ModelingOptions { Model = model, OllamaEndpoint = new Uri(endpoint) }));
		await Assert.ThrowsAsync<ModelingProviderException>(() => client.CompleteAsync("rules", "data", TestContext.Current.CancellationToken));
		Assert.Equal(0, handler.Calls);
	}

	[Fact]
	public async Task OversizedResponsesAreRejected()
	{
		using var handler = new Exchange((_, _) => Task.FromResult(Reply(new string('x', 1024))));
		using var http = new HttpClient(handler);
		var client = new OllamaModelingClient(http, Options.Create(new ModelingOptions { Model = "fixture", MaxResponseBytes = 64 }));
		await Assert.ThrowsAsync<ModelingProviderException>(() => client.CompleteAsync("rules", "data", TestContext.Current.CancellationToken));
	}

	private static HttpResponseMessage Reply(string json) => new(HttpStatusCode.OK)
	{
		Content = new StringContent(json, Encoding.UTF8, "application/json")
	};

	private sealed class Exchange(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
	{
		public int Calls { get; private set; }
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Calls++;
			return send(request, cancellationToken);
		}
	}
}
