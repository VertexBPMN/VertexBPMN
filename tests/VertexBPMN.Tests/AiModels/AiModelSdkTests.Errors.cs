using System.Net;
using System.Text;
using VertexBPMN.Sdk;

namespace VertexBPMN.Tests.AiModels;

public sealed partial class AiModelSdkTests
{
	[Fact]
	public async Task PreCancelledCreationLeavesTheTenantEmptyAsync()
	{
		using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
		await cancellation.CancelAsync();
		var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Admin.CreateAiModelConnectionAsync(Cloud(), cancellation.Token));
		Assert.Equal(cancellation.Token, error.CancellationToken);
		Assert.Empty(await Manager.ListAiModelConnectionsAsync(Token));
	}

	[Fact]
	public async Task ForbiddenAndConflictCarryTheirStatusWithoutExposingKeysOrProblemDetailsAsync()
	{
		var request = Cloud();
		var key = request.ApiKey!;
		var denied = await Assert.ThrowsAsync<HttpRequestException>(() => Manager.CreateAiModelConnectionAsync(request, Token));
		Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
		Assert.False(denied.ToString().Contains(key, StringComparison.Ordinal));
		var created = await Admin.CreateAiModelConnectionAsync(request, Token);
		var stale = await Assert.ThrowsAsync<HttpRequestException>(() => Admin.UpdateAiModelConnectionAsync(created.Id,
			request with { ExpectedVersion = created.Version - 1 }, Token));
		Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
		Assert.False(stale.ToString().Contains(key, StringComparison.Ordinal));
		Assert.DoesNotContain("AI-MODEL-VERSION", stale.ToString(), StringComparison.Ordinal);
		Assert.Equal(created.Version, (await Manager.GetAiModelConnectionAsync(created.Id, Token)).Version);
	}

	[Theory]
	[InlineData("")]
	[InlineData("  ")]
	[InlineData(".")]
	[InlineData("..")]
	[InlineData("part/feature")]
	[InlineData(@"part\feature")]
	public async Task InvalidBindingSegmentsAreRejectedBeforeDispatchAsync(string featureKey)
	{
		using var exchange = new ErrorResponse("ignored");
		using var http = new HttpClient(exchange) { BaseAddress = new Uri("https://sdk.example/") };
		var sdk = new VertexBpmnClient(http);
		await Assert.ThrowsAnyAsync<ArgumentException>(() => sdk.SetAiModelBindingAsync(featureKey, new(Guid.NewGuid(), 0), Token));
		await Assert.ThrowsAnyAsync<ArgumentException>(() => sdk.RemoveAiModelBindingAsync(featureKey, 1, Token));
		await Assert.ThrowsAnyAsync<ArgumentException>(() => sdk.RevokeAiModelConsentAsync(featureKey, 1, Token));
		Assert.Equal(0, exchange.Calls);
	}

	[Fact]
	public async Task EncodesFeatureAsOneSegmentAndDiscardsAnUntrustedHttpErrorBodyAsync()
	{
		var canary = Guid.NewGuid().ToString("N");
		using var exchange = new ErrorResponse(canary);
		using var http = new HttpClient(exchange) { BaseAddress = new Uri("https://sdk.example/") };
		var sdk = new VertexBpmnClient(http);
		var error = await Assert.ThrowsAsync<HttpRequestException>(() => sdk.RevokeAiModelConsentAsync("Plan ü?#", 7, Token));
		Assert.Equal(HttpStatusCode.Conflict, error.StatusCode);
		Assert.False(error.ToString().Contains(canary, StringComparison.Ordinal));
		Assert.Null(error.InnerException);
		Assert.Equal(1, exchange.Calls);
		Assert.Equal("/api/ai-models/bindings/Plan%20%C3%BC%3F%23/consent?expectedVersion=7", exchange.PathAndQuery);
	}

	private sealed class ErrorResponse(string message) : HttpMessageHandler
	{
		internal int Calls { get; private set; }
		internal string? PathAndQuery { get; private set; }

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			Calls++;
			PathAndQuery = request.RequestUri!.PathAndQuery;
			return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict)
			{
				Content = new StringContent(message, Encoding.UTF8, "text/plain")
			});
		}
	}
}
