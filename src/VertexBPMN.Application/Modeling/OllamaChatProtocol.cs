using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VertexBPMN.Application.Modeling;

public static class OllamaChatProtocol
{
	private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web)
	{
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
	};

	public static HttpContent CreateContent(string model, string systemInstructions, string userData, string? format)
	{
		var payload = new
		{
			model,
			format,
			stream = false,
			think = false,
			messages = new[]
			{
				new { role = "system", content = systemInstructions },
				new { role = "user", content = userData }
			},
			options = new { temperature = 0, num_predict = 4096 }
		};
		return JsonContent.Create(payload, options: RequestJson);
	}

	public static string ReadMessage(JsonElement? root)
	{
		if (root is not { ValueKind: JsonValueKind.Object } result ||
			!result.TryGetProperty("done", out var done) || done.ValueKind != JsonValueKind.True ||
			!result.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object ||
			(message.TryGetProperty("tool_calls", out var calls) && (calls.ValueKind != JsonValueKind.Array || calls.GetArrayLength() > 0)) ||
			!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.String)
		{
			throw new ModelingProviderException();
		}
		return content.GetString()!;
	}
}
