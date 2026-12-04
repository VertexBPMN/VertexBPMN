using System.Net;
using System.Net.Sockets;
using System.Text;
using Moq;
using VertexBPMN.Application.Connectors;
using VertexBPMN.Infrastructure.AiModels;

namespace VertexBPMN.Tests.Modeling;

public sealed class AiModelEndpointTransportTests
{
	private const string Host = "models.example";
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public void RejectsSynchronousRequestsBeforeResolvingTheDestination()
	{
		var network = new Mock<IConnectorNetworkTransport>(MockBehavior.Strict);
		var validator = new AiModelEndpointValidator(AiModelEndpointValidatorTests.Configuration(), network.Object);
		using var transport = new HttpMessageInvoker(validator.CreateHandler("ApiKey"));
		using var request = new HttpRequestMessage(HttpMethod.Post, "https://models.example/v1/messages");
		Assert.Throws<NotSupportedException>(() => transport.Send(request, Token));
		network.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task RejectsAnOverriddenHostBeforeOpeningATransportAsync()
	{
		var network = new Mock<IConnectorNetworkTransport>(MockBehavior.Strict);
		var validator = new AiModelEndpointValidator(AiModelEndpointValidatorTests.Configuration(), network.Object);
		using var transport = new HttpMessageInvoker(validator.CreateHandler("ApiKey"));
		using var request = new HttpRequestMessage(HttpMethod.Post, "https://models.example/v1/messages");
		request.Headers.Host = "other.example";
		await Assert.ThrowsAsync<AiModelEndpointException>(() => transport.SendAsync(request, Token));
		network.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task ReportsAnUnresolvableNameWithoutDisclosingTheEndpointAsync()
	{
		var network = new Mock<IConnectorNetworkTransport>(MockBehavior.Strict);
		network.Setup(transport => transport.ResolveAsync(Host, Token)).ThrowsAsync(new SocketException((int)SocketError.HostNotFound));
		var validator = new AiModelEndpointValidator(AiModelEndpointValidatorTests.Configuration(), network.Object);
		var error = await Assert.ThrowsAsync<AiModelEndpointException>(() => validator.ValidateAsync("https://models.example", "ApiKey", Token));
		Assert.DoesNotContain(Host, error.Message, StringComparison.OrdinalIgnoreCase);
		network.Verify(transport => transport.ResolveAsync(Host, Token), Times.Once);
		network.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task ReportsAnUnreachableLocalServerAfterTryingItsValidatedAddressAsync()
	{
		var network = new Mock<IConnectorNetworkTransport>(MockBehavior.Strict);
		var address = new IPEndPoint(IPAddress.Loopback, 11434);
		network.Setup(transport => transport.ConnectAsync(address, It.IsAny<CancellationToken>()))
			.ThrowsAsync(new SocketException((int)SocketError.ConnectionRefused));
		var validator = new AiModelEndpointValidator(AiModelEndpointValidatorTests.Configuration(), network.Object);
		using var transport = new HttpMessageInvoker(validator.CreateHandler("LocalEndpoint"));
		using var request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:11434/api/chat");
		await Assert.ThrowsAsync<HttpRequestException>(() => transport.SendAsync(request, Token));
		network.Verify(transport => transport.ConnectAsync(address, It.IsAny<CancellationToken>()), Times.AtLeastOnce);
		network.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task RechecksDnsAtConnectionTimeAndNeverOpensASocketForTheChangedAddressAsync()
	{
		var network = new Mock<IConnectorNetworkTransport>(MockBehavior.Strict);
		network.SetupSequence(transport => transport.ResolveAsync(Host, It.IsAny<CancellationToken>()))
			.ReturnsAsync([IPAddress.Parse("8.8.8.8")])
			.ReturnsAsync([IPAddress.Parse("10.2.3.4")]);
		var validator = new AiModelEndpointValidator(AiModelEndpointValidatorTests.Configuration(), network.Object);
		var registered = await validator.ValidateAsync("https://models.example/v1", "ApiKey", Token);
		using var client = new HttpClient(validator.CreateHandler("ApiKey"));
		using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(registered, "chat/completions"));

		await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync(request, Token));
		network.Verify(transport => transport.ResolveAsync(Host, It.IsAny<CancellationToken>()), Times.Exactly(2));
		network.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task ConnectsToTheValidatedAddressAndReturnsThePrivateRedirectWithoutFollowingItAsync()
	{
		var address = IPAddress.Parse("10.1.2.3");
		var endpoint = new IPEndPoint(address, 11434);
		var network = new Mock<IConnectorNetworkTransport>(MockBehavior.Strict);
		network.Setup(transport => transport.ResolveAsync(Host, It.IsAny<CancellationToken>())).ReturnsAsync([address]);
		await using var stream = new RedirectResponseStream();
		network.Setup(transport => transport.ConnectAsync(endpoint, It.IsAny<CancellationToken>())).ReturnsAsync(stream);
		var validator = new AiModelEndpointValidator(AiModelEndpointValidatorTests.Configuration(Host), network.Object);
		using var client = new HttpClient(validator.CreateHandler("LocalEndpoint"));
		using var request = new HttpRequestMessage(HttpMethod.Post, "http://models.example:11434/api/chat");

		using var response = await client.SendAsync(request, Token);
		Assert.Equal(HttpStatusCode.Found, response.StatusCode);
		Assert.Equal(new Uri(RedirectResponseStream.Location), response.Headers.Location);
		Assert.True(stream.RequestBytes > 0);
		network.Verify(transport => transport.ResolveAsync(Host, It.IsAny<CancellationToken>()), Times.Once);
		network.Verify(transport => transport.ConnectAsync(endpoint, It.IsAny<CancellationToken>()), Times.Once);
		network.VerifyNoOtherCalls();
	}

	[Fact]
	public async Task CancellationPreventsResolutionAndConnectionAsync()
	{
		var network = new Mock<IConnectorNetworkTransport>(MockBehavior.Strict);
		var validator = new AiModelEndpointValidator(AiModelEndpointValidatorTests.Configuration(), network.Object);
		using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
		await cancellation.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
			validator.ValidateAsync("https://models.example/v1", "ApiKey", cancellation.Token));
		network.VerifyNoOtherCalls();
	}

	// SocketsHttpHandler writes the request and parses this byte stream as an HTTP response.
	// Separate reads and writes preserve both directions without opening a listening socket.
	private sealed class RedirectResponseStream() : MemoryStream(Encoding.ASCII.GetBytes(
		$"HTTP/1.1 302 Found\r\nLocation: {Location}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"))
	{
		internal const string Location = "http://10.99.0.7/other";
		internal int RequestBytes { get; private set; }

		public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
		{
			cancellationToken.ThrowIfCancellationRequested();
			RequestBytes += buffer.Length;
			return ValueTask.CompletedTask;
		}

		public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
			=> WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
	}
}
