namespace VertexBPMN.Sdk.AiModels;

public sealed record AiModelBindingInfo(string FeatureKey, Guid? ConnectionId, long Version, DateTime? ConsentedAt,
	string? ConsentedBy, IReadOnlyList<string> DataClasses, bool RequiresConsent, bool IsBlocked);
