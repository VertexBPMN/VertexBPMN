namespace VertexBPMN.Sdk.Modeling;

public sealed record ModelingOperation(string Kind, string ElementId, string? ProcessId = null, string? Name = null, string? TaskType = null, string? SourceId = null, string? TargetId = null, string? GatewayType = null, string? Expression = null);
