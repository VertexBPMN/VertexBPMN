using System.Text.Json.Serialization;

namespace VertexBPMN.Sdk.AiModels;

public sealed record AiModelBindingWrite([property: JsonRequired] Guid ConnectionId, [property: JsonRequired] long ExpectedVersion,
	long? ConsentedConnectionVersion = null);
