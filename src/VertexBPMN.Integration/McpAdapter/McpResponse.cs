using System.Text.Json;

namespace VertexBPMN.McpAdapter;

internal sealed record McpResponse(JsonElement Payload, IAsyncEnumerable<JsonElement>? Events = null);
