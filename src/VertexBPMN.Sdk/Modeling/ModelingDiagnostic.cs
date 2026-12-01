namespace VertexBPMN.Sdk.Modeling;

public sealed record ModelingDiagnostic(string Code, string Severity, string Message, string? ElementId);
