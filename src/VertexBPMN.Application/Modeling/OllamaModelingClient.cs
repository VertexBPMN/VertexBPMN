using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace VertexBPMN.Application.Modeling;

public sealed class OllamaModelingClient(HttpClient client, IOptions<ModelingOptions> options) : IModelingLlmClient
{
	private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web)
	{
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
	};

	public string ModelVersion => options.Value.Model;

	public Task<string> CompleteAsync(string systemInstructions, string userData, CancellationToken cancellationToken) =>
		SendAsync(systemInstructions, userData, null, cancellationToken);

	public Task<string> CompleteJsonAsync(string systemInstructions, string userData, CancellationToken cancellationToken) =>
		SendAsync(systemInstructions, userData, "json", cancellationToken);

	private async Task<string> SendAsync(string systemInstructions, string userData, string? format, CancellationToken cancellationToken)
	{
		var settings = options.Value;
		if (string.IsNullOrWhiteSpace(ModelVersion) || !settings.OllamaEndpoint.IsAbsoluteUri ||
			!settings.OllamaEndpoint.IsLoopback || settings.OllamaEndpoint.Scheme is not ("http" or "https") ||
			settings.OllamaEndpoint.UserInfo.Length != 0 || settings.OllamaEndpoint.Query.Length != 0 || settings.OllamaEndpoint.Fragment.Length != 0)
		{
			throw new ModelingProviderException();
		}
		var payload = new
		{
			model = ModelVersion,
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
		using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(settings.OllamaEndpoint, "api/chat"))
		{
			Content = JsonContent.Create(payload, options: RequestJson)
		};
		try
		{
			using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
			response.EnsureSuccessStatusCode();
			await response.Content.LoadIntoBufferAsync(settings.MaxResponseBytes, cancellationToken);
			using var document = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken);
			var root = document?.RootElement;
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
		catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException)
		{
			throw new ModelingProviderException();
		}
	}
}
