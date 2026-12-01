namespace VertexBPMN.Sdk.Modeling;

public sealed record ModelingDefinition(Guid Id, string Key, string Name, int Version, string? BpmnXml);
