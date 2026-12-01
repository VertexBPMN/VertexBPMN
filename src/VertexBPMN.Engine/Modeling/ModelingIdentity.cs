using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Engine.Modeling;

internal sealed record ModelingIdentity(string Subject, string TenantId)
{
	internal static async Task<ModelingIdentity> ReadAsync(ClaimsPrincipal caller, BpmnDbContext database, CancellationToken token)
	{
		if (caller.Identity?.IsAuthenticated != true)
		{
			throw new ModelingRequestException(401, "MODEL-AUTH", "Anmeldung erforderlich.");
		}
		var subject = caller.FindFirstValue("sub") ?? caller.FindFirstValue(ClaimTypes.NameIdentifier);
		var tenant = caller.FindFirstValue("tenant_id");
		if (string.IsNullOrWhiteSpace(subject) || subject.Length > 512 || string.IsNullOrWhiteSpace(tenant) || tenant.Length > 64 ||
			tenant.AsSpan().Trim().Length != tenant.Length ||
			(!caller.IsInRole("ReadOnly") && !caller.IsInRole("ProcessManager") && !caller.IsInRole("Admin")))
		{
			throw Forbidden();
		}
		if (!await database.FeatureFlags.AsNoTracking().AnyAsync(f => f.Name == "ai-modeling" && f.Enabled, token))
		{
			throw new ModelingRequestException(503, "MODEL-FLAG-OFF", "Die KI-Modellierung ist deaktiviert.");
		}
		return new(subject, tenant);
	}

	internal static async Task<ModelingIdentity> ManageAsync(ClaimsPrincipal caller, BpmnDbContext database, CancellationToken token)
	{
		var actor = await ReadAsync(caller, database, token);
		return caller.IsInRole("ProcessManager") || caller.IsInRole("Admin") ? actor : throw Forbidden();
	}

	internal static ModelingRequestException Forbidden() => new(403, "MODEL-FORBIDDEN", "Berechtigung fehlt.");
}
