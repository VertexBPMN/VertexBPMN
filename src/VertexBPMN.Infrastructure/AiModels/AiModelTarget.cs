namespace VertexBPMN.Infrastructure.AiModels;

public sealed record AiModelTarget(string Kind, string Protocol, Uri BaseUri, string Model)
{
	public static void ValidateProtocol(string kind, string protocol)
	{
		if ((kind, protocol) is not (("LocalEndpoint", "ollama" or "openai-chat") or ("ApiKey", "openai-chat" or "anthropic-messages")))
		{
			throw new AiModelUsageException(AiModelUsageFailure.InvalidConnection);
		}
	}
}
