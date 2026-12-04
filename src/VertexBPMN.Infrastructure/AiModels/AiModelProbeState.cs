using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Infrastructure.AiModels;

public static class AiModelProbeState
{
	public static void Invalidate(BpmnDbContext database, AiModelConnection connection)
	{
		ArgumentNullException.ThrowIfNull(database);
		ArgumentNullException.ThrowIfNull(connection);
		connection.LastTestAt = null;
		connection.LastTestStatus = null;
		connection.LastTestLatencyMs = null;
		// A probe can have filled these columns since this context loaded an untested row.
		var entry = database.Entry(connection);
		entry.Property(c => c.LastTestAt).IsModified = true;
		entry.Property(c => c.LastTestStatus).IsModified = true;
		entry.Property(c => c.LastTestLatencyMs).IsModified = true;
	}
}
