namespace VertexBPMN.Domain.Entities;

public sealed class AiModelAuditRecord
{
	public Guid Id { get; set; }
	public string TenantId { get; set; } = string.Empty;
	public string UserId { get; set; } = string.Empty;
	public string Action { get; set; } = string.Empty;
	public string ResourceId { get; set; } = string.Empty;
	public long TimestampUtcTicks { get; set; }
}
