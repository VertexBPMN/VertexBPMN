using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;

namespace VertexBPMN.Portal.Bff;

internal static class OfflineDraftOwner
{
	internal const string HeaderName = "X-Vertex-Draft-Owner";

	internal static string? Get(ClaimsPrincipal user)
	{
		var subject = user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier);
		var tenant = user.FindFirstValue("tenant_id");
		if (user.Identity?.IsAuthenticated != true || subject is null || string.IsNullOrWhiteSpace(subject.Value) || string.IsNullOrWhiteSpace(tenant))
		{
			return null;
		}
		var identity = JsonSerializer.SerializeToUtf8Bytes(new[] { user.FindFirstValue("iss") ?? subject.Issuer, tenant, subject.Value });
		return Convert.ToHexString(SHA256.HashData(identity));
	}
}
