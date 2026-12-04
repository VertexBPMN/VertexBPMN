namespace VertexBPMN.Domain.Entities;

public sealed class AiFeatureBinding
{
	public string TenantId { get; set; } = string.Empty;
	public string FeatureKey { get; set; } = string.Empty;
	public Guid ConnectionId { get; set; }
	public DateTime? ConsentedAt { get; set; }
	public string? ConsentedBy { get; set; }
	public string ConsentedDataClasses { get; set; } = "[]";
	public long Version { get; set; } = 1;
}
