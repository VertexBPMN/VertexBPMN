using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Api.Controllers;

#pragma warning disable CA1515 // Public MVC controller and its documented wire contracts.

[ApiController]
[Authorize(Policy = "TenantReadOnly")]
[Route("api/history/by-process-instance/{instanceId:guid}/page")]
public sealed class InstanceHistoryPageController(BpmnDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<InstanceHistoryPage>> Read(Guid instanceId, [FromQuery] string? after, CancellationToken cancellationToken)
    {
        var tenant = User.FindFirstValue("tenant_id");
        if (string.IsNullOrWhiteSpace(tenant))
        {
            return Forbid();
        }

        var owner = await db.ProcessInstances.Where(instance => instance.Id == instanceId)
            .Select(instance => instance.TenantId).SingleOrDefaultAsync(cancellationToken);
        if (!string.Equals(owner, tenant, StringComparison.Ordinal))
        {
            return NotFound();
        }

        var preceding = 0;
        var anchorId = Guid.Empty;
        if (after is not null)
        {
            var separator = after.IndexOf('.', StringComparison.Ordinal);
            if (separator <= 0 || !int.TryParse(after.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out preceding)
                || preceding <= 0 || preceding > int.MaxValue - 64 || !Guid.TryParseExact(after.AsSpan(separator + 1), "N", out anchorId))
            {
                return BadRequest();
            }
        }

        // Read the previous anchor and this page together. A late commit sorting before the
        // anchor shifts its position and requires replay instead of losing the new history entry.
        var rows = await db.HistoryEvents.AsNoTracking().Where(item => item.ProcessInstanceId == instanceId && item.TenantId == tenant)
            .OrderBy(item => item.Timestamp).ThenBy(item => item.Id)
            .Skip(preceding == 0 ? 0 : preceding - 1).Take(preceding == 0 ? 64 : 65)
            .Select(item => new InstanceHistoryEntry(item.Id, item.ProcessInstanceId, item.EventType, item.Timestamp, item.ElementId))
            .ToListAsync(cancellationToken);
        if (preceding != 0)
        {
            if (rows.Count == 0 || rows[0].Id != anchorId)
            {
                return Conflict(new { code = "history_cursor_changed" });
            }
            rows.RemoveAt(0);
        }
        var cursor = rows.Count == 0 ? after : string.Create(CultureInfo.InvariantCulture, $"{preceding + rows.Count}.{rows[^1].Id:N}");
        return new InstanceHistoryPage(rows, cursor);
    }

    public sealed record InstanceHistoryPage(IReadOnlyList<InstanceHistoryEntry> Events, string? NextCursor);
    public sealed record InstanceHistoryEntry(Guid Id, Guid InstanceId, string Type, DateTime Timestamp, string ElementId);
}
