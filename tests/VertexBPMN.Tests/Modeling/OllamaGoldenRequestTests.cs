using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using VertexBPMN.Application.Modeling;

namespace VertexBPMN.Tests.Modeling;

public sealed class OllamaGoldenRequestTests
{
	internal const string SystemInstructions = "Regeln";
	internal const string UserData = "Entwurf\nprüfen";

	[Fact]
	public Task CompleteMatchesGoldenRequestAsync() =>
		AssertGoldenRequestAsync("complete.json", (client, token) => client.CompleteAsync(SystemInstructions, UserData, token));

	[Fact]
	public Task CompleteJsonMatchesGoldenRequestAsync() =>
		AssertGoldenRequestAsync("complete-json.json", (client, token) => client.CompleteJsonAsync(SystemInstructions, UserData, token));

	private static async Task AssertGoldenRequestAsync(string fixtureName, Func<IModelingLlmClient, CancellationToken, Task<string>> complete)
	{
		var token = TestContext.Current.CancellationToken;
		using var handler = new GoldenRequestHandler(fixtureName);
		using var http = new HttpClient(handler);
		var client = new OllamaModelingClient(http, Options.Create(new ModelingOptions { Model = "fixture" }));

		Assert.Equal("{}", await complete(client, token));
		Assert.Equal(1, handler.Calls);
	}

	internal sealed class GoldenRequestHandler(string fixtureName) : HttpMessageHandler
	{
		internal int Calls { get; private set; }

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Calls++;
			var path = Path.Combine(AppContext.BaseDirectory, "TestData", "Modeling", "Ollama", fixtureName);
			using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(path, cancellationToken));
			var expected = fixture.RootElement;
			Assert.Equal(expected.GetProperty("method").GetString(), request.Method.Method);
			Assert.Equal(expected.GetProperty("url").GetString(), request.RequestUri!.AbsoluteUri);
			AssertHeaders(expected.GetProperty("headers"), request.Headers);
			AssertHeaders(expected.GetProperty("contentHeaders"), request.Content!.Headers);

			var expectedBody = Encoding.UTF8.GetBytes(expected.GetProperty("body").GetRawText());
			Assert.Equal(expectedBody, await request.Content.ReadAsByteArrayAsync(cancellationToken));
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent("""{"done":true,"message":{"content":"{}"}}""", Encoding.UTF8, "application/json")
			};
		}

		private static void AssertHeaders(JsonElement expected, HttpHeaders headers)
		{
			Assert.Equal(expected.EnumerateArray().Select(header => header.GetString()),
				headers.NonValidated.Select(header => $"{header.Key}: {header.Value}"), StringComparer.Ordinal);
		}
	}
}
