using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using VertexBPMN.Infrastructure.SourceControl;

namespace VertexBPMN.Infrastructure.Networking;

internal static class RemoteEndpointAddress
{
	[SuppressMessage("Security", "S1313", Justification = "Fixed Azure, AWS and Google platform endpoints must remain blocked even on operator-approved networks.")]
	private static readonly HashSet<IPAddress> CloudPlatformAddresses =
	[
		IPAddress.Parse("168.63.129.16"),
		IPAddress.Parse("fd00:ec2::254"),
		IPAddress.Parse("fd20:ce::254")
	];

	internal static bool IsPublic(IPAddress address) =>
		SourceControlHttps.IsPublicAddress(address) && !CloudPlatformAddresses.Contains(address);

	internal static bool IsPrivate(IPAddress address)
	{
		var bytes = address.GetAddressBytes();
		if (address.AddressFamily == AddressFamily.InterNetworkV6)
		{
			return address.ScopeId == 0 && (bytes[0] & 0xfe) == 0xfc && !CloudPlatformAddresses.Contains(address);
		}
		return bytes is [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _];
	}
}
