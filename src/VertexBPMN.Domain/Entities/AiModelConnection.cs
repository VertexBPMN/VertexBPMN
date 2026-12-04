namespace VertexBPMN.Domain.Entities;

public sealed class AiModelConnection
{
	public Guid Id { get; set; } = Guid.NewGuid();
	public string TenantId { get; set; } = string.Empty;
	public string Name { get; set; } = string.Empty;
	public string Kind { get; set; } = string.Empty;
	public string Protocol { get; set; } = string.Empty;
	public string BaseUrl { get; set; } = string.Empty;
	public string Model { get; set; } = string.Empty;
	public string? CredentialId { get; set; }
	public bool OwnsCredential { get; set; }
	public DateTime? CredentialChangedAt { get; set; }
	public string? ReasoningEffort { get; set; }
	public int? TimeoutSeconds { get; set; }
	public bool Enabled { get; set; } = true;
	public DateTime? LastUsedAt { get; set; }
	public DateTime? LastTestAt { get; set; }
	public string? LastTestStatus { get; set; }
	public int? LastTestLatencyMs { get; set; }
	public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
	public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
	public long Version { get; set; } = 1;
}
