namespace VertexBPMN.Infrastructure.AiModels;

public enum AiModelProviderFailure
{
	Authentication,
	Network,
	Timeout,
	ModelNotFound,
	RateLimit,
	ProviderError,
	InvalidResponse,
	ResponseTooLarge
}
