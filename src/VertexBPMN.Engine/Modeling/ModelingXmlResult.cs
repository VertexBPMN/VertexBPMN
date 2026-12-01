using VertexBPMN.Domain.Model.Bpmn;

namespace VertexBPMN.Engine.Modeling;

public sealed record ModelingXmlResult(string Xml, IReadOnlyList<ValidationDiagnostic> Diagnostics);
