namespace VertexBPMN.Domain.Entities;

public sealed class ModelingGenerationQuota
{
	public string TenantId { get; set; } = string.Empty;
	public long Revision { get; set; }
	public string RequestTicksJson { get; set; } = "[]";
}
