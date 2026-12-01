namespace VertexBPMN.Sdk.Modeling;

public sealed record ModelingPreview(string BpmnXml, IReadOnlyList<string> Added, IReadOnlyList<string> Removed, IReadOnlyList<string> Changed, IReadOnlyList<ModelingDiagnostic> Diagnostics);
