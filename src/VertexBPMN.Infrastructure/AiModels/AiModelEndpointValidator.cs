using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using VertexBPMN.Application.Connectors;
using VertexBPMN.Infrastructure.Networking;

namespace VertexBPMN.Infrastructure.AiModels;

public sealed partial class AiModelEndpointValidator(IConfiguration configuration, IConnectorNetworkTransport network)
{
	private enum Destination { Loopback, Private, Public }

	/// <summary>Validates a registry entry and normalizes its path as a directory for relative protocol URLs.</summary>
	public async Task<Uri> ValidateAsync(string endpoint, string kind, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
		{
			throw new AiModelEndpointException();
		}
		var destination = GetDestination(uri, kind);
		await ResolveAsync(uri, destination, token);
		const char directorySeparator = '/';
		return uri.AbsolutePath.EndsWith(directorySeparator, StringComparison.Ordinal)
			? uri : new UriBuilder(uri) { Path = uri.AbsolutePath + directorySeparator }.Uri;
	}

	private Destination GetDestination(Uri uri, string kind)
	{
		if (!uri.IsAbsoluteUri || uri.Scheme is not ("http" or "https") || !uri.IsWellFormedOriginalString() ||
			uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6) ||
			uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.Port <= 0 ||
			!HasUnambiguousAuthority(uri))
		{
			throw new AiModelEndpointException();
		}
		var host = uri.IdnHost.TrimEnd('.');
		var literal = IPAddress.TryParse(host, out var parsed) ? CanonicalAddress(parsed) : null;
		var loopbackHost = literal is null
			? string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
			: IPAddress.IsLoopback(literal);
		var destination = kind switch
		{
			"LocalEndpoint" when loopbackHost => Destination.Loopback,
			"LocalEndpoint" when IsAllowlisted(host) => Destination.Private,
			"ApiKey" when !loopbackHost && uri.Scheme == "https" => Destination.Public,
			_ => throw new AiModelEndpointException()
		};
		if (literal is not null && !MatchesDestination(literal, destination))
		{
			throw new AiModelEndpointException();
		}
		return destination;
	}

	private static bool HasUnambiguousAuthority(Uri uri)
	{
		// Uri normalizes legacy IPv4 integers and drops empty userinfo, empty ports and IPv6 zone identifiers.
		var original = uri.OriginalString.AsSpan();
		var authority = original[(uri.Scheme.Length + 3)..];
		var end = authority.IndexOfAny('/', '?', '#');
		if (end >= 0)
		{
			authority = authority[..end];
		}
		if (authority.IsEmpty || authority.ContainsAny('@', '%', '\\') || authority[^1] == ':')
		{
			return false;
		}
		if (uri.HostNameType != UriHostNameType.IPv4)
		{
			return uri.HostNameType != UriHostNameType.Dns || !IPAddress.TryParse(uri.IdnHost.TrimEnd('.'), out _);
		}
		var port = authority.IndexOf(':');
		var rawHost = port < 0 ? authority : authority[..port];
		return rawHost.SequenceEqual(uri.IdnHost);
	}

	private bool IsAllowlisted(string host)
	{
		foreach (var entry in configuration.GetSection("AiModels:AllowedHosts").GetChildren())
		{
			var value = entry.Value?.Trim().TrimEnd('.');
			if (string.IsNullOrEmpty(value))
			{
				continue;
			}
			string canonical;
			if (IPAddress.TryParse(value, out var address))
			{
				canonical = address.ToString();
			}
			else
			{
				try
				{
					canonical = new IdnMapping().GetAscii(value);
				}
				catch (ArgumentException)
				{
					continue;
				}
			}
			if (string.Equals(host, canonical, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	private async Task<IPAddress[]> ResolveAsync(Uri uri, Destination destination, CancellationToken token)
	{
		var host = uri.IdnHost;
		IPAddress[] addresses;
		try
		{
			addresses = IPAddress.TryParse(host, out var parsed) ? [parsed] : await network.ResolveAsync(host, token);
		}
		catch (SocketException)
		{
			throw new AiModelEndpointException();
		}
		if (addresses.Length == 0 || addresses.Any(address => !MatchesDestination(address, destination)))
		{
			throw new AiModelEndpointException();
		}
		return addresses;
	}

	private static IPAddress CanonicalAddress(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

	private static bool MatchesDestination(IPAddress address, Destination destination)
	{
		if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0)
		{
			return false;
		}
		address = CanonicalAddress(address);
		return destination switch
		{
			Destination.Loopback => IPAddress.IsLoopback(address),
			Destination.Private => RemoteEndpointAddress.IsPrivate(address),
			Destination.Public => RemoteEndpointAddress.IsPublic(address),
			_ => false
		};
	}
}
