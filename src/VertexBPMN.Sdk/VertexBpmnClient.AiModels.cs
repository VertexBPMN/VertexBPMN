using System.Globalization;
using System.Net.Http.Json;
using VertexBPMN.Sdk.AiModels;

namespace VertexBPMN.Sdk;

public sealed partial class VertexBpmnClient
{
	private const string AiConnections = "api/ai-models/connections";
	private const string AiBindings = "api/ai-models/bindings";
	private const string AiSettings = "api/ai-models/settings";

	public Task<IReadOnlyList<AiModelConnectionInfo>> ListAiModelConnectionsAsync(CancellationToken cancellationToken = default) =>
		ReadAiModelAsync<IReadOnlyList<AiModelConnectionInfo>>(HttpMethod.Get, AiConnections, null, cancellationToken);

	public Task<AiModelConnectionInfo> GetAiModelConnectionAsync(Guid id, CancellationToken cancellationToken = default) =>
		ReadAiModelAsync<AiModelConnectionInfo>(HttpMethod.Get, $"{AiConnections}/{id:D}", null, cancellationToken);

	public Task<AiModelConnectionInfo> CreateAiModelConnectionAsync(AiModelConnectionWrite request, CancellationToken cancellationToken = default) =>
		ReadAiModelAsync<AiModelConnectionInfo>(HttpMethod.Post, AiConnections, request, cancellationToken);

	public Task<AiModelConnectionInfo> UpdateAiModelConnectionAsync(Guid id, AiModelConnectionWrite request, CancellationToken cancellationToken = default) =>
		ReadAiModelAsync<AiModelConnectionInfo>(HttpMethod.Put, $"{AiConnections}/{id:D}", request, cancellationToken);

	public Task DeleteAiModelConnectionAsync(Guid id, long expectedVersion, CancellationToken cancellationToken = default) =>
		DeleteAiModelAsync($"{AiConnections}/{id:D}", expectedVersion, cancellationToken);

	public Task<AiModelTestResult> TestAiModelConnectionAsync(Guid id, CancellationToken cancellationToken = default) =>
		ReadAiModelAsync<AiModelTestResult>(HttpMethod.Post, $"{AiConnections}/{id:D}/test", null, cancellationToken);

	public Task<AiModelConnectionInfo> ReplaceAiModelKeyAsync(Guid id, AiModelKeyWrite request, CancellationToken cancellationToken = default) =>
		ReadAiModelAsync<AiModelConnectionInfo>(HttpMethod.Put, $"{AiConnections}/{id:D}/key", request, cancellationToken);

	public Task<IReadOnlyList<AiModelBindingInfo>> ListAiModelBindingsAsync(CancellationToken cancellationToken = default) =>
		ReadAiModelAsync<IReadOnlyList<AiModelBindingInfo>>(HttpMethod.Get, AiBindings, null, cancellationToken);

	public Task<AiModelBindingInfo> SetAiModelBindingAsync(string featureKey, AiModelBindingWrite request, CancellationToken cancellationToken = default) =>
		ReadAiModelAsync<AiModelBindingInfo>(HttpMethod.Put, AiBindingPath(featureKey), request, cancellationToken);

	public Task RemoveAiModelBindingAsync(string featureKey, long expectedVersion, CancellationToken cancellationToken = default) =>
		DeleteAiModelAsync(AiBindingPath(featureKey), expectedVersion, cancellationToken);

	public Task<AiModelBindingInfo> RevokeAiModelConsentAsync(string featureKey, long expectedVersion, CancellationToken cancellationToken = default) =>
		ReadAiModelAsync<AiModelBindingInfo>(HttpMethod.Delete, WithExpectedVersion(AiBindingPath(featureKey) + "/consent", expectedVersion), null, cancellationToken);

	public Task<AiModelSettings> GetAiModelSettingsAsync(CancellationToken cancellationToken = default) =>
		ReadAiModelAsync<AiModelSettings>(HttpMethod.Get, AiSettings, null, cancellationToken);

	public Task<AiModelSettings> SetAiModelSettingsAsync(AiModelSettingsWrite request, CancellationToken cancellationToken = default) =>
		ReadAiModelAsync<AiModelSettings>(HttpMethod.Put, AiSettings, request, cancellationToken);

	private static string AiBindingPath(string featureKey)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(featureKey);
		if (featureKey is "." or ".." || featureKey.AsSpan().ContainsAny('/', '\\'))
		{
			throw new ArgumentException("Ungültiger Feature-Schlüssel.", nameof(featureKey));
		}
		return AiBindings + "/" + Uri.EscapeDataString(featureKey);
	}

	private static string WithExpectedVersion(string path, long expectedVersion) =>
		string.Create(CultureInfo.InvariantCulture, $"{path}?expectedVersion={expectedVersion}");

	private async Task DeleteAiModelAsync(string path, long expectedVersion, CancellationToken token)
	{
		using var response = await SendAiModelAsync(HttpMethod.Delete, WithExpectedVersion(path, expectedVersion), null, token);
	}

	private async Task<T> ReadAiModelAsync<T>(HttpMethod method, string path, object? body, CancellationToken token)
	{
		using var response = await SendAiModelAsync(method, path, body, token);
		return await response.Content.ReadFromJsonAsync<T>(JsonOptions, token) ?? throw new InvalidOperationException("Die Modellverwaltung lieferte kein Ergebnis.");
	}

	private async Task<HttpResponseMessage> SendAiModelAsync(HttpMethod method, string path, object? body, CancellationToken token)
	{
		token.ThrowIfCancellationRequested();
		using var request = CreateRequest(method, path, body);
		var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
		if (response.IsSuccessStatusCode)
		{
			return response;
		}
		var status = response.StatusCode;
		response.Dispose();
		throw new HttpRequestException("Die Modellverwaltung hat die Anfrage abgewiesen.", null, status);
	}
}
