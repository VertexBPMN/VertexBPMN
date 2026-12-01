namespace VertexBPMN.Domain.Entities;

public sealed class ProcessModelDraft
{
	public Guid Id { get; set; }
	public string TenantId { get; set; } = string.Empty;
	public string CreatedBy { get; set; } = string.Empty;
	public string? ApprovedBy { get; set; }
	public string? Xml { get; set; }
	public ProcessModelDraftState State { get; set; }
	public int Revision { get; set; }
	public string DiagnosticsJson { get; set; } = "[]";
	public string PromptVersion { get; set; } = string.Empty;
	public string ModelVersion { get; set; } = string.Empty;
	public string PromptHash { get; set; } = string.Empty;
	public int PromptLength { get; set; }
	public int RepairAttempts { get; set; }
	public Guid? DeployedDefinitionId { get; set; }
}
