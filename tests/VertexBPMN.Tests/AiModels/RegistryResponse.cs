using System.Net;
using System.Text.Json;

namespace VertexBPMN.Tests.AiModels;

internal sealed record RegistryResponse(HttpStatusCode Status, string Body, TimeSpan? RetryAfter)
{
	internal JsonElement Json => JsonSerializer.Deserialize<JsonElement>(Body);
}
