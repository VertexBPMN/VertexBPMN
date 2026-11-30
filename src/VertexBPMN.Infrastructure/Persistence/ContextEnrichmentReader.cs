using Microsoft.EntityFrameworkCore;
using VertexBPMN.Application.Handlers;
using VertexBPMN.Domain.Exceptions;

namespace VertexBPMN.Infrastructure.Persistence;

internal sealed class ContextEnrichmentReader(BpmnDbContext db) : IContextEnrichmentReader
{
    public async Task<Dictionary<string, object>?> ReadAsync(string tenantId, string query, CancellationToken cancellationToken)
    {
        var (source, key) = query.Split(':', 2) switch
        {
            [var kind, { Length: > 0 } value] => (kind, value),
            _ => throw InvalidQuery()
        };
        if (source == "definition")
        {
            var row = await db.ProcessDefinitions.Where(d => d.TenantId == tenantId && d.Key == key)
                .OrderByDescending(d => d.Version).Select(d => new { d.Id, d.TenantId, d.Key, d.Name, d.Version })
                .FirstOrDefaultAsync(cancellationToken);
            return row?.TenantId == tenantId && row.Key == key ? new(StringComparer.Ordinal)
            {
                ["id"] = row.Id, ["key"] = row.Key, ["name"] = row.Name, ["version"] = row.Version
            } : null;
        }
        if (source == "instance" && Guid.TryParse(key, out var id))
        {
            var row = await db.ProcessInstances.Where(i => i.TenantId == tenantId && i.Id == id)
                .Select(i => new { i.Id, i.TenantId, i.ProcessDefinitionId, i.ProcessId, i.State, i.Revision })
                .SingleOrDefaultAsync(cancellationToken);
            return row?.TenantId == tenantId ? new(StringComparer.Ordinal)
            {
                ["id"] = row.Id, ["definitionId"] = row.ProcessDefinitionId, ["processId"] = row.ProcessId,
                ["state"] = row.State, ["revision"] = row.Revision
            } : null;
        }
        throw InvalidQuery();
    }

    private static ServiceTaskExecutionException InvalidQuery() => new("Expected definition:<key> or instance:<guid> for context:query.");
}
