namespace VertexBPMN.Domain.Entities;

public sealed class ModelingAuditRecord
{
	public Guid Id { get; set; }
	public Guid DraftId { get; set; }
	public int Revision { get; set; }
	public long TimestampUtcTicks { get; set; }
	public string UserId { get; set; } = string.Empty;
	public string TenantId { get; set; } = string.Empty;
	public string Action { get; set; } = string.Empty;
	public string DetailsJson { get; set; } = string.Empty;
}
