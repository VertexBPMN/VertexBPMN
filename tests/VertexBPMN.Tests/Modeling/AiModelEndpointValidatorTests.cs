using System.Net;
using Microsoft.Extensions.Configuration;
using Moq;
using VertexBPMN.Application.Connectors;
using VertexBPMN.Infrastructure.AiModels;

namespace VertexBPMN.Tests.Modeling;

public sealed class AiModelEndpointValidatorTests
{
	private const string Local = "LocalEndpoint";
	private const string Cloud = "ApiKey";
	private const string PublicAddress = "8.8.8.8";
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Theory]
	[InlineData("http://127.0.0.1:11434/", Local, null, null, true)]
	[InlineData("http://127.0.0.2/", Local, null, null, true)]
	[InlineData("https://[::1]:65535/", Local, null, null, true)]
	[InlineData("http://localhost:1/v1", Local, null, "127.0.0.1", true)]
	[InlineData("http://localhost/", Local, null, "::1", true)]
	[InlineData("http://localhost/", Local, null, PublicAddress, false)]
	[InlineData("http://[::ffff:127.0.0.1]/", Local, null, null, true)]
	[InlineData("http://10.2.3.4/", Local, "10.2.3.4", null, true)]
	[InlineData("http://10.2.3.4/", Local, null, null, false)]
	[InlineData("http://172.16.0.1/", Local, "172.16.0.1", null, true)]
	[InlineData("http://172.31.255.254/", Local, "172.31.255.254", null, true)]
	[InlineData("http://172.32.0.1/", Local, "172.32.0.1", null, false)]
	[InlineData("http://192.168.3.4/", Local, "192.168.3.4", null, true)]
	[InlineData("http://192.168.3.4/", Local, null, null, false)]
	[InlineData("https://[fc00::42]/", Local, "fc00::42", null, true)]
	[InlineData("https://[fd01::42]/", Local, null, null, false)]
	[InlineData("https://[fd01::42]/", Local, "fd01::42", null, true)]
	[InlineData("https://büro.example/v1", Local, "xn--bro-hoa.example", "10.1.2.3", true)]
	[InlineData("https://XN--BRO-HOA.example/v1", Local, "büro.example", "10.1.2.3", true)]
	[InlineData("https://child.models.example/", Local, "models.example", "10.1.2.3", false)]
	[InlineData("https://models.example/", Local, "*.example", "10.1.2.3", false)]
	[InlineData("https://models.example/", Local, "models.example", PublicAddress, false)]
	[InlineData("https://models.example/", Local, "models.example", "127.0.0.1", false)]
	[InlineData("https://models.example/", Local, null, PublicAddress, false)]
	[InlineData("https://models.example/v1", Cloud, null, PublicAddress, true)]
	[InlineData("https://models.example/", Cloud, null, "2606:4700:4700::1111", true)]
	[InlineData("http://models.example/", Cloud, null, PublicAddress, false)]
	[InlineData("https://models.example/", Cloud, "models.example", "192.168.3.4", false)]
	[InlineData("https://models.example/", Cloud, null, "::ffff:10.1.2.3", false)]
	[InlineData("https://localhost/", Cloud, null, "127.0.0.1", false)]
	[InlineData("https://models.example/", Cloud, null, "169.254.1.1", false)]
	[InlineData("https://[fe80::42]/", Local, "fe80::42", null, false)]
	[InlineData("https://[fe80::42%251]/", Local, "fe80::42", null, false)]
	[InlineData("http://169.254.169.254/", Local, "169.254.169.254", null, false)]
	[InlineData("https://models.example/", Cloud, null, "168.63.129.16", false)]
	[InlineData("https://models.example/", Local, "models.example", "fd00:ec2::254", false)]
	[InlineData("https://models.example/", Local, "models.example", "fd20:ce::254", false)]
	[InlineData("https://0.0.0.0/", Cloud, null, null, false)]
	[InlineData("https://[::]/", Cloud, null, null, false)]
	[InlineData("https://224.0.0.1/", Cloud, null, null, false)]
	[InlineData("https://134744072/", Cloud, null, null, false)]
	[InlineData("https://0x08080808/", Cloud, null, null, false)]
	[InlineData("https://010.010.010.010/", Cloud, null, null, false)]
	[InlineData("https://8.8.2056/", Cloud, null, null, false)]
	[InlineData("file:///model", Local, null, null, false)]
	[InlineData("/v1/models", Local, null, null, false)]
	[InlineData("https://user@models.example/", Cloud, null, PublicAddress, false)]
	[InlineData("https://@models.example/", Cloud, null, PublicAddress, false)]
	[InlineData("https://models.example/?x=1", Cloud, null, PublicAddress, false)]
	[InlineData("https://models.example/#fragment", Cloud, null, PublicAddress, false)]
	[InlineData("https://models.example:0/", Cloud, null, PublicAddress, false)]
	[InlineData("https://models.example:65536/", Cloud, null, PublicAddress, false)]
	[InlineData("https://models.example:/", Cloud, null, PublicAddress, false)]
	[InlineData("https://models.example/", Cloud, null, null, false)]
	public async Task ClassifiesEndpointsByAddressKindAndOperatorAllowlistAsync(
		string input, string kind, string? allowedHost, string? dnsAddress, bool permitted)
	{
		var network = new Mock<IConnectorNetworkTransport>(MockBehavior.Strict);
		var answers = dnsAddress is null ? Array.Empty<IPAddress>() : [IPAddress.Parse(dnsAddress)];
		network.Setup(transport => transport.ResolveAsync(It.IsAny<string>(), Token)).ReturnsAsync(answers);
		var validator = new AiModelEndpointValidator(Configuration(allowedHost), network.Object);

		if (permitted)
		{
			var endpoint = await validator.ValidateAsync(input, kind, Token);
			Assert.Equal(new Uri(input).AbsoluteUri.TrimEnd('/') + "/", endpoint.AbsoluteUri);
		}
		else
		{
			await Assert.ThrowsAsync<AiModelEndpointException>(() => validator.ValidateAsync(input, kind, Token));
		}
		network.Verify(transport => transport.ConnectAsync(It.IsAny<IPEndPoint>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task APrivateRecordInAMixedDnsAnswerRejectsTheEntireCloudEndpointAsync()
	{
		var network = new Mock<IConnectorNetworkTransport>(MockBehavior.Strict);
		network.Setup(transport => transport.ResolveAsync("models.example", Token))
			.ReturnsAsync([IPAddress.Parse(PublicAddress), IPAddress.Parse("192.168.3.4")]);
		var validator = new AiModelEndpointValidator(Configuration(), network.Object);
		await Assert.ThrowsAsync<AiModelEndpointException>(() => validator.ValidateAsync("https://models.example/", Cloud, Token));
		network.Verify(transport => transport.ResolveAsync("models.example", Token), Times.Once);
		network.VerifyNoOtherCalls();
	}

	internal static IConfiguration Configuration(string? allowedHost = null) =>
		new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
		{
			["AiModels:AllowedHosts:0"] = allowedHost
		}).Build();
}
