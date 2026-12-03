using System.Diagnostics.CodeAnalysis;

namespace VertexBPMN.Sdk.AiModels;

[method: SuppressMessage("Design", "CA1054", Justification = "The API returns the stored address as text for round trips through the configuration form.")]
public sealed record AiModelConnectionInfo(
	Guid Id,
	string Name,
	string Kind,
	string Protocol,
	string BaseUrl,
	string Model,
	string? ReasoningEffort,
	int? TimeoutSeconds,
	bool Enabled,
	bool HasKey,
	DateTime? KeyChangedAt,
	DateTime? LastUsedAt,
	DateTime? LastTestAt,
	string? LastTestStatus,
	int? LastTestLatencyMs,
	DateTime CreatedAt,
	DateTime UpdatedAt,
	long Version);
