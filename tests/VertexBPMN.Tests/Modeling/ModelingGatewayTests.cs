using System.Net;
using Microsoft.AspNetCore.Http;
using VertexBPMN.McpModeling;

namespace VertexBPMN.Tests.Modeling;

public sealed class ModelingGatewayTests
{
	[Theory]
	[InlineData(null, 200, 401)]
	[InlineData("Basic test", 200, 401)]
	[InlineData("Bearer test", 401, 401)]
	[InlineData("Bearer test", 403, 403)]
	[InlineData("Bearer test", 500, 503)]
	[InlineData("Bearer test", 200, 503)]
	public async Task MissingCredentialsOrUnreadableFlagFailClosed(string? header, int upstream, int expected)
	{
		using var handler = new FlagResponse((HttpStatusCode)upstream);
		using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };
		var context = new DefaultHttpContext();
		context.Request.Headers.Authorization = header;
		var gateway = new ModelingGateway(http, new HttpContextAccessor { HttpContext = context });
		Assert.Equal(expected, await gateway.CheckFlagAsync(TestContext.Current.CancellationToken));
		Assert.Equal(header == "Bearer test", handler.Called);
	}

	private sealed class FlagResponse(HttpStatusCode status) : HttpMessageHandler
	{
		internal bool Called { get; private set; }
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Called = true;
			return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("invalid") });
		}
	}
}
