using System.Net.Mail;
using System.Net;
using System.Net.Sockets;
using System.Text;
using VertexBPMN.Application.Connectors;
using VertexBPMN.Domain.Exceptions;

namespace VertexBPMN.Tests.Unit.Application;

public sealed class EmailConnectorTransportTests
{
	[Fact]
	public async Task LocalRelayReceivesTheConfiguredMessage()
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(20));
		using var relay = new TcpListener(IPAddress.Loopback, 0);
		relay.Start();
		var attributes = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["vertex:connector.ssl"] = "false", ["vertex:connector.smtpHost"] = "127.0.0.1",
			["vertex:connector.smtpPort"] = ((IPEndPoint)relay.LocalEndpoint).Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
			["vertex:connector.to"] = "recipient@example.test", ["vertex:connector.from"] = "sender@example.test",
			["vertex:connector.subject"] = "Local qualification", ["vertex:connector.body"] = "Recorded by the loopback relay."
		};
		var context = Context() with { Attributes = attributes };
		var sending = new EmailConnectorExecutor().ExecuteAsync(context, timeout.Token);
		string message;
		ConnectorExecutionResult sent;
		try
		{
			message = await ReceiveMailAsync(relay, timeout.Token);
		}
		finally
		{
			sent = await sending;
		}
		Assert.True(sent.Success);
		Assert.Contains("RCPT TO:<recipient@example.test>", message, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("Subject: Local qualification", message, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("Recorded by the loopback relay.", message, StringComparison.Ordinal);
	}

	private static async Task<string> ReceiveMailAsync(TcpListener relay, CancellationToken ct)
	{
		using var connection = await relay.AcceptTcpClientAsync(ct);
		await using var stream = connection.GetStream();
		using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
		await using var writer = new StreamWriter(stream, Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
		await writer.WriteLineAsync("220 localhost test relay".AsMemory(), ct);
		var message = new StringBuilder();
		var inMessage = false;
		while (await reader.ReadLineAsync(ct) is { } line)
		{
			message.AppendLine(line);
			if (inMessage && line != ".") { continue; }
			if (line == ".")
			{
				await writer.WriteLineAsync("250 queued".AsMemory(), ct);
				break;
			}
			inMessage = string.Equals(line, "DATA", StringComparison.OrdinalIgnoreCase);
			await writer.WriteLineAsync((inMessage ? "354 send data" : "250 OK").AsMemory(), ct);
		}
		return message.ToString();
	}

	[Fact]
	public void RemoteTransportRequiresTlsByDefault()
	{
		using var client = new SmtpClient("mail.example.test");
		EmailConnectorExecutor.ConfigureTransport(client, Context());
		Assert.True(client.EnableSsl);
	}

	[Theory]
	[InlineData("mail.example.test", null)]
	[InlineData("192.168.1.10", null)]
	[InlineData("localhost.example.test", null)]
	[InlineData("127.0.0.1", "credential-canary")]
	[InlineData("localhost", "credential-canary")]
	public void PlaintextRejectsRemoteHostsAndCredentials(string host, string? secret)
	{
		using var client = new SmtpClient(host);
		var exception = Assert.Throws<ServiceTaskExecutionException>(
			() => EmailConnectorExecutor.ConfigureTransport(client, Context("false", secret)));
		Assert.DoesNotContain("credential-canary", exception.Message, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("localhost", "127.0.0.1")]
	[InlineData("127.0.0.1", "127.0.0.1")]
	[InlineData("::1", "::1")]
	public void ExplicitLocalTestingUsesLiteralLoopbackWithoutCredentials(string host, string expectedHost)
	{
		using var client = new SmtpClient(host);
		EmailConnectorExecutor.ConfigureTransport(client, Context("false"));
		Assert.False(client.EnableSsl);
		Assert.Equal(expectedHost, client.Host);
	}

	private static ConnectorExecutionContext Context(string? ssl = null, string? secret = null)
	{
		var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
		if (ssl is not null)
		{
			attributes["vertex:connector.ssl"] = ssl;
		}

		return new ConnectorExecutionContext("tenant-a", "email", "send", null,
			attributes, new Dictionary<string, object>(StringComparer.Ordinal),
			new ConnectorRetryPolicy(1), CredentialSecret: secret);
	}
}
