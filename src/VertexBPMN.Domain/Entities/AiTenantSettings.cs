namespace VertexBPMN.Domain.Entities;

public sealed class AiTenantSettings
{
	public string TenantId { get; set; } = string.Empty;
	public bool LocalOnly { get; set; }
	public string TestRequestTicksJson { get; set; } = "[]";
	public long Version { get; set; } = 1;
}
