using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace VertexBPMN.Application.Modeling;

public sealed class OllamaModelingClient(HttpClient client, IOptions<ModelingOptions> options) : IModelingLlmClient
{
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
		using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(settings.OllamaEndpoint, "api/chat"))
		{
			Content = OllamaChatProtocol.CreateContent(ModelVersion, systemInstructions, userData, format)
		};
		try
		{
			using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
			response.EnsureSuccessStatusCode();
			await response.Content.LoadIntoBufferAsync(settings.MaxResponseBytes, cancellationToken);
			using var document = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken);
			return OllamaChatProtocol.ReadMessage(document?.RootElement);
		}
		catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException)
		{
			throw new ModelingProviderException();
		}
	}
}
