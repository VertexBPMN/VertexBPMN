using VertexBPMN.Domain.Model.Bpmn;

namespace VertexBPMN.Engine.Modeling;

public sealed record GeneratedProcessDraft(string? Xml, IReadOnlyList<ValidationDiagnostic> Diagnostics, int RepairAttempts,
	string PromptVersion, string ModelVersion)
{
	public string Status => Xml is null ? "Invalid" : "Draft";
}
