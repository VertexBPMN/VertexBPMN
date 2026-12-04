using System.Diagnostics.CodeAnalysis;

namespace VertexBPMN.Sdk.AiModels;

[method: SuppressMessage("Design", "CA1054", Justification = "The endpoint validator needs the original wire text before URI normalization.")]
public sealed record AiModelConnectionWrite(
	string Name,
	string Kind,
	string Protocol,
	string BaseUrl,
	string Model,
	string? ReasoningEffort = null,
	int? TimeoutSeconds = null,
	bool Enabled = true,
	string? ApiKey = null,
	long? ExpectedVersion = null)
{
	public override string ToString() => nameof(AiModelConnectionWrite);
}
