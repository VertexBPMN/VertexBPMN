using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using VertexBPMN.Application.Modeling;

namespace VertexBPMN.Infrastructure.AiModels;

public sealed partial class AiModelProviderClient
{
	private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web)
	{
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
	};

	private HttpRequestMessage CreateRequest(string instructions, string userData, Output output)
	{
		if (!Uri.TryCreate(connection.BaseUrl, UriKind.Absolute, out var address) ||
			address.Scheme is not ("http" or "https") || address.UserInfo.Length != 0 ||
			address.Query.Length != 0 || address.Fragment.Length != 0 || (connection.Kind == "ApiKey" && address.Scheme != "https"))
		{
			throw new AiModelProviderException(AiModelProviderFailure.Network);
		}
		const char directorySeparator = '/';
		var directory = address.AbsolutePath.EndsWith(directorySeparator, StringComparison.Ordinal)
			? address : new UriBuilder(address) { Path = address.AbsolutePath + directorySeparator }.Uri;
		var relative = connection.Protocol switch
		{
			"ollama" => "api/chat",
			"openai-chat" => "chat/completions",
			"anthropic-messages" => "messages",
			_ => throw new AiModelProviderException(AiModelProviderFailure.ProviderError)
		};
		var user = new { role = "user", content = userData };
		var messages = output == Output.Probe ? [user] : new[] { new { role = "system", content = instructions }, user };
		var content = connection.Protocol switch
		{
			"ollama" when output == Output.Probe => JsonContent.Create(new
			{
				model = ModelVersion,
				stream = false,
				think = false,
				messages,
				options = new { num_predict = 1 }
			}, options: RequestJson),
			"ollama" => OllamaChatProtocol.CreateContent(ModelVersion, instructions, userData, output == Output.Json ? "json" : null),
			"openai-chat" => JsonContent.Create(new
			{
				model = ModelVersion,
				messages,
				reasoning_effort = IsGpt62() && !string.IsNullOrWhiteSpace(connection.ReasoningEffort) ? connection.ReasoningEffort : null,
				response_format = output == Output.Json && HasOpenAiJsonMode(address) ? new { type = "json_object" } : null,
				max_completion_tokens = output == Output.Probe && connection.Kind == "ApiKey" ? 1 : (int?)null,
				max_tokens = output == Output.Probe && connection.Kind == "LocalEndpoint" ? 1 : (int?)null
			}, options: RequestJson),
			_ => JsonContent.Create(new
			{
				model = ModelVersion,
				messages = new[] { user },
				system = output == Output.Probe ? null : instructions,
				max_tokens = output == Output.Probe ? 1 : 4096
			}, options: RequestJson)
		};
		var request = new HttpRequestMessage(HttpMethod.Post, new Uri(directory, relative)) { Content = content };
		if (connection.Protocol == "anthropic-messages")
		{
			request.Headers.Add("anthropic-version", "2026-10-21");
		}
		return request;
	}

	private bool IsGpt62() => string.Equals(ModelVersion, "gpt-6.2", StringComparison.OrdinalIgnoreCase) ||
		ModelVersion.StartsWith("gpt-6.2-", StringComparison.OrdinalIgnoreCase);

	private bool HasOpenAiJsonMode(Uri address) =>
		string.Equals(address.IdnHost, "api.openai.com", StringComparison.OrdinalIgnoreCase) &&
		ModelVersion is "gpt-6.2-astra" or "gpt-6.2-sol" or "gpt-4o" or "gpt-4o-mini" or "gpt-4-turbo"
			or "gpt-4o-2024-08-06" or "gpt-4o-mini-2024-07-18";

	private string ReadResponse(JsonElement root, Output output)
	{
		if (root.ValueKind != JsonValueKind.Object || HasValue(root, "error") || TextProperty(root, "type") == "error")
		{
			throw InvalidResponse();
		}
		return connection.Protocol switch
		{
			"ollama" => OllamaChatProtocol.ReadMessage(root),
			"openai-chat" => ReadOpenAi(root, output),
			"anthropic-messages" => ReadAnthropic(root, output),
			_ => throw InvalidResponse()
		};
	}

	private static string ReadOpenAi(JsonElement root, Output output)
	{
		if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
		{
			throw InvalidResponse();
		}
		var choice = choices[0];
		if (!choice.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
		{
			throw InvalidResponse();
		}
		if (TextProperty(message, "role") is not (null or "assistant") || HasValue(message, "refusal") || HasValue(message, "function_call"))
		{
			throw InvalidResponse();
		}
		if (message.TryGetProperty("tool_calls", out var calls) && calls.ValueKind != JsonValueKind.Null &&
			(calls.ValueKind != JsonValueKind.Array || calls.GetArrayLength() != 0))
		{
			throw InvalidResponse();
		}
		var reason = TextProperty(choice, "finish_reason");
		if (output == Output.Probe && reason == "length")
		{
			// A reasoning model can spend its entire one-token probe budget before emitting visible text.
			return string.Empty;
		}
		if (reason is not (null or "stop"))
		{
			throw InvalidResponse();
		}
		return TextProperty(message, "content") ?? throw InvalidResponse();
	}

	private static string ReadAnthropic(JsonElement root, Output output)
	{
		if (TextProperty(root, "role") is not (null or "assistant") || TextProperty(root, "type") is not (null or "message") ||
			!root.TryGetProperty("content", out var blocks) || blocks.ValueKind != JsonValueKind.Array)
		{
			throw InvalidResponse();
		}
		var reason = TextProperty(root, "stop_reason");
		var truncatedProbe = output == Output.Probe && reason == "max_tokens";
		if (!truncatedProbe && reason is not (null or "end_turn" or "stop_sequence"))
		{
			throw InvalidResponse();
		}
		var text = new StringBuilder();
		foreach (var block in blocks.EnumerateArray())
		{
			switch (TextProperty(block, "type"))
			{
				case "text":
					text.Append(TextProperty(block, "text") ?? throw InvalidResponse());
					break;
				case "thinking":
				case "redacted_thinking":
					break;
				default:
					throw InvalidResponse();
			}
		}
		return text.Length > 0 || truncatedProbe ? text.ToString() : throw InvalidResponse();
	}

	private static bool HasValue(JsonElement element, string property) =>
		element.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null;

	private static string? TextProperty(JsonElement element, string property) =>
		element.TryGetProperty(property, out var value) ? value.GetString() : null;

	private static AiModelProviderException InvalidResponse() => new(AiModelProviderFailure.InvalidResponse);
}
