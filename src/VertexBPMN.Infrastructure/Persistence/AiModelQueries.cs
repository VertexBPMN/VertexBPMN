using VertexBPMN.Domain.Entities;

namespace VertexBPMN.Infrastructure.Persistence;

public sealed class AiModelQueries
{
	public AiModelQueries(BpmnDbContext database, string tenantId)
	{
		ArgumentNullException.ThrowIfNull(database);
		ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
		if (tenantId.Length > 64 || tenantId.AsSpan().Trim().Length != tenantId.Length)
		{
			throw new ArgumentException("Ungültige Mandantenkennung.", nameof(tenantId));
		}
		Connections = database.AiModelConnections.Where(connection => connection.TenantId == tenantId);
		Bindings = database.AiFeatureBindings.Where(binding => binding.TenantId == tenantId);
		Settings = database.AiTenantSettings.Where(settings => settings.TenantId == tenantId);
	}

	public IQueryable<AiModelConnection> Connections { get; }
	public IQueryable<AiFeatureBinding> Bindings { get; }
	public IQueryable<AiTenantSettings> Settings { get; }
}
