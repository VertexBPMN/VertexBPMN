namespace VertexBPMN.Sdk.Modeling;

public sealed record ModelingDraft(Guid Id, string State, int Revision, string? BpmnXml, IReadOnlyList<ModelingDiagnostic> Diagnostics, string CreatedBy, string? ApprovedBy, Guid? DeployedDefinitionId);
