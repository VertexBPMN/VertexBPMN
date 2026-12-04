namespace VertexBPMN.Sdk.AiModels;

public sealed record AiModelKeyWrite(string ApiKey, long ExpectedVersion)
{
	public override string ToString() => nameof(AiModelKeyWrite);
}
