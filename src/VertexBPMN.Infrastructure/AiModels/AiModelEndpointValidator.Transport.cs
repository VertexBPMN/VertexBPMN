using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace VertexBPMN.Infrastructure.AiModels;

public sealed partial class AiModelEndpointValidator
{
	/// <summary>Creates a direct transport whose connection pool is dedicated to one connection kind.</summary>
	[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The returned DelegatingHandler owns and disposes its inner SocketsHttpHandler.")]
	public HttpMessageHandler CreateHandler(string kind)
	{
		if (kind is not ("LocalEndpoint" or "ApiKey"))
		{
			throw new AiModelEndpointException();
		}
		var sockets = new SocketsHttpHandler
		{
			AllowAutoRedirect = false,
			UseCookies = false,
			UseProxy = false,
			ActivityHeadersPropagator = null,
			SslOptions = { CertificateRevocationCheckMode = X509RevocationMode.Online },
			ConnectCallback = (context, token) => ConnectAsync(context, kind, token)
		};
		return new TargetGuard(this, kind, sockets);
	}

	private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, string kind, CancellationToken token)
	{
		var uri = context.InitialRequestMessage.RequestUri ?? throw new AiModelEndpointException();
		if (context.DnsEndPoint.Port != uri.Port ||
			!string.Equals(context.DnsEndPoint.Host, uri.IdnHost, StringComparison.OrdinalIgnoreCase))
		{
			throw new AiModelEndpointException();
		}
		var addresses = await ResolveAsync(uri, GetDestination(uri, kind), token);
		foreach (var address in addresses)
		{
			try
			{
				return await network.ConnectAsync(new IPEndPoint(address, uri.Port), token);
			}
			catch (SocketException)
			{
				token.ThrowIfCancellationRequested();
			}
		}
		throw new HttpRequestException("Das geprüfte Modellziel ist nicht erreichbar.");
	}

	private sealed class TargetGuard(AiModelEndpointValidator validator, string kind, HttpMessageHandler inner) : DelegatingHandler(inner)
	{
		protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
			throw new NotSupportedException("Modellaufrufe verwenden den asynchronen Transport.");

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			validator.GetDestination(request.RequestUri ?? throw new AiModelEndpointException(), kind);
			// QUIC does not use the TCP ConnectCallback. Never propagate a caller-supplied host override.
			if (request.Version.Major > 2 || request.VersionPolicy == HttpVersionPolicy.RequestVersionOrHigher ||
				request.Headers.Host is not null || (kind == "LocalEndpoint" && request.Headers.Authorization is not null))
			{
				throw new AiModelEndpointException();
			}
			return base.SendAsync(request, cancellationToken);
		}
	}
}
