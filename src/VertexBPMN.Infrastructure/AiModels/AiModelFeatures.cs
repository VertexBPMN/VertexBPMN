using System.Collections.Immutable;

namespace VertexBPMN.Infrastructure.AiModels;

public static class AiModelFeatures
{
	public const string Generate = "modeling.generate";
	public const string Change = "modeling.change";
	public const string ChatRouting = "chat.routing";

	public static ImmutableArray<string> DataClasses(string featureKey) => featureKey switch
	{
		Generate => ["Beschreibungstext", "Entwurf und Diagnosen bei Reparaturen"],
		Change => ["Prozessmodell", "Änderungsanweisung"],
		ChatRouting => ["Nutzernachricht"],
		_ => throw new AiModelUsageException(AiModelUsageFailure.UnknownFeature)
	};
}
