namespace VertexBPMN.Domain.Model.Bpmn;

/// <summary>A top-level process or supported global task in a definitions document.</summary>
public sealed record BpmnCallableElement(string Id, string Type, string? Name, BpmnTask? GlobalTask = null);
