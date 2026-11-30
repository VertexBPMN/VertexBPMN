using Microsoft.Extensions.Logging;
using System.Net;
using System.Text.Json;
using Moq;
using Shouldly;
using VertexBPMN.Application.Handlers;

namespace VertexBPMN.Tests.Integration.Handlers;

public sealed class ContextEnrichmentServiceTaskHandlerTests : IDisposable
{
	public void Dispose() => _httpClient.Dispose();

	private readonly Mock<HttpMessageHandler> _httpMessageHandlerMock;
	private readonly HttpClient _httpClient;

	public ContextEnrichmentServiceTaskHandlerTests()
	{
		_httpMessageHandlerMock = new Mock<HttpMessageHandler>();
		_httpClient = new HttpClient(_httpMessageHandlerMock.Object);
	}

	[Theory]
	[InlineData("customer", "customer123")]
	[InlineData("order", "order456")]
	[InlineData("product", "product789")]
	[InlineData("account", "account101")]
	public async Task ExecuteAsync_WithDifferentDataTypes_ShouldEnrichAppropriately(string dataType, string entityId)
	{
		// Arrange
		var logger = new Mock<ILogger<ContextEnrichmentServiceTaskHandler>>();
		var handler = new ContextEnrichmentServiceTaskHandler(_httpClient, logger.Object, OpenTelemetry.Trace.TracerProvider.Default);

		var attributes = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			{ "context:sourceType", "mock" },
			{ "context:dataType", dataType },
			{ "context:resultVariable", $"{dataType}Context" }
		};

		var variables = new Dictionary<string, object>(StringComparer.Ordinal)
		{
			{ "entityId", entityId }
		};

		// Act
		await handler.ExecuteAsync(attributes, variables, TestContext.Current.CancellationToken);

		// Assert
		variables.ShouldContainKey($"{dataType}Context");
		var result = Assert.IsType<string>(variables[$"{dataType}Context"]);
		result.ShouldContain(dataType);
		result.ShouldContain(entityId);
	}

	[Fact]
	public async Task RetrySendsANewRequestWithTheSameBodyAndTransformsTheSuccessfulResponse()
	{
		using var transport = new RetryTransport();
		using var client = new HttpClient(transport, disposeHandler: false);
		var handler = new ContextEnrichmentServiceTaskHandler(client, Mock.Of<ILogger<ContextEnrichmentServiceTaskHandler>>(), OpenTelemetry.Trace.TracerProvider.Default);
		var settings = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["context:sourceType"] = "rest", ["context:sourceUrl"] = "https://context.example.test/info",
			["context:httpMethod"] = "POST", ["context:query"] = "{request}", ["context:retryCount"] = "1",
			["context:filter"] = "$.record", ["context:transform"] = "{number: data.n + 1}"
		};
		var values = new Dictionary<string, object>(StringComparer.Ordinal) { ["request"] = "lookup" };
		await handler.ExecuteAsync(settings, values, TestContext.Current.CancellationToken);
		Assert.Collection(transport.Bodies, first => Assert.Equal("lookup", first), second => Assert.Equal("lookup", second));
		Assert.Equal(3, JsonSerializer.SerializeToElement(values["enrichedContext"]).GetProperty("number").GetInt32());
	}

	private sealed class RetryTransport : HttpMessageHandler
	{
		internal List<string> Bodies { get; } = [];
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
			return Bodies.Count == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
				: new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"record\":{\"n\":2}}") };
		}
	}

	[Fact]
	public async Task OversizedFileFailsBeforePublishingItsContent()
	{
		var path = Path.GetTempFileName();
		try
		{
			await using (var stream = File.OpenWrite(path))
			{
				stream.SetLength((1024 * 1024) + 1);
			}
			var handler = new ContextEnrichmentServiceTaskHandler(_httpClient, Mock.Of<ILogger<ContextEnrichmentServiceTaskHandler>>(), OpenTelemetry.Trace.TracerProvider.Default);
			var settings = new Dictionary<string, string>(StringComparer.Ordinal) { ["context:sourceType"] = "file", ["context:sourceUrl"] = path };
			var values = new Dictionary<string, object>(StringComparer.Ordinal);
			await Assert.ThrowsAsync<VertexBPMN.Domain.Exceptions.ServiceTaskExecutionException>(() => handler.ExecuteAsync(settings, values, TestContext.Current.CancellationToken));
			Assert.Empty(values);
		}
		finally
		{
			File.Delete(path);
		}
	}
}
