using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Moq;
using Moq.Protected;
using VertexBPMN.Application;

namespace VertexBPMN.Tests.Integration.Mcp;

public sealed class McpAgentServiceTests
{
	private readonly string _agentFilePath = Path.Combine(Directory.GetCurrentDirectory(), "TestData", "agents.json");

	[Fact]
	public async Task CallAgentAsync_ReturnsResponse()
	{
		var configuration = new ConfigurationBuilder()
			.AddJsonFile(_agentFilePath)
			.Build();
		var handler = new Mock<HttpMessageHandler>();
		using var response = new HttpResponseMessage(HttpStatusCode.OK)
		{
			Content = new StringContent("{\"result\":\"ok\"}", Encoding.UTF8, "application/json")
		};
		handler
			.Protected()
			.Setup<Task<HttpResponseMessage>>(
				"SendAsync",
				ItExpr.IsAny<HttpRequestMessage>(),
				ItExpr.IsAny<CancellationToken>())
			.ReturnsAsync(response);
		using var httpClient = new HttpClient(handler.Object);
		using var service = new McpAgentService(configuration, httpClient);
		var input = new JsonObject { ["input"] = "Test" };
		var resp = await service.CallAgentAsync("NLP", input, TestContext.Current.CancellationToken);
		Assert.NotNull(resp);
	}

	[Fact]
	public async Task WaitForAgentResponseAsyncRejectsUnknownTicket()
	{
		var configuration = new ConfigurationBuilder()
			.AddJsonFile(_agentFilePath)
			.Build();
		using var httpClient = new HttpClient();
		using var service = new McpAgentService(configuration, httpClient);
		await Assert.ThrowsAsync<KeyNotFoundException>(() => service.WaitForAgentResponseAsync("unknown", TestContext.Current.CancellationToken));
	}
}
