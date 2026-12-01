namespace VertexBPMN.Sdk.Modeling;

public sealed record ModelingChangeProposal(int Revision, IReadOnlyList<ModelingOperation> Operations, ModelingPreview Preview, string Confirmation);
