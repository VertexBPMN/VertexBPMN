namespace VertexBPMN.Infrastructure.AiModels;

public enum AiModelUsageFailure
{
	UnknownFeature,
	ReservedFeature,
	UnknownConnection,
	UnknownBinding,
	InvalidConnection,
	DisabledConnection,
	LocalOnly,
	ConsentRequired,
	StaleConsent,
	BoundKindChange,
	InvalidSubject
}
