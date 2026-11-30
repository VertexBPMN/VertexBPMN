namespace VertexBPMN.Application.Handlers;

/// <summary>Reads a projection of a persisted record belonging to the runtime tenant.</summary>
public interface IContextEnrichmentReader
{
    Task<Dictionary<string, object>?> ReadAsync(string tenantId, string query, CancellationToken cancellationToken);
}
