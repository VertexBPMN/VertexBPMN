using System.Net;
using System.Net.Http.Headers;
using ModelContextProtocol;
using VertexBPMN.Sdk;

namespace VertexBPMN.McpModeling;

internal sealed class ModelingGateway(HttpClient http, IHttpContextAccessor accessor)
{
	private AuthenticationHeaderValue? Bearer =>
		AuthenticationHeaderValue.TryParse(accessor.HttpContext?.Request.Headers.Authorization, out var value) &&
		string.Equals(value.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(value.Parameter) ? value : null;

	internal async Task<int> CheckFlagAsync(CancellationToken token)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, "api/feature-flags");
		if (Bearer is not { } header)
		{
			return 401;
		}
		request.Headers.Authorization = header;
		try
		{
			using var response = await http.SendAsync(request, token);
			if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
			{
				return (int)response.StatusCode;
			}
			response.EnsureSuccessStatusCode();
			var flags = await response.Content.ReadFromJsonAsync<Dictionary<string, bool>>(token);
			return flags?.GetValueOrDefault("ai-modeling") == true ? 200 : 503;
		}
		catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException || (ex is OperationCanceledException && !token.IsCancellationRequested))
		{
			return 503;
		}
	}

	internal Task<T> ManageAsync<T>(Func<VertexBpmnClient, Task<T>> call)
	{
		var user = accessor.HttpContext?.User;
		if (user is null || (!user.IsInRole("Admin") && !user.IsInRole("ProcessManager")))
		{
			throw new McpException("Berechtigung fehlt.");
		}
		return CallAsync(call);
	}

	[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0054", Justification = "MCP clients may receive tool errors. Keep upstream exception details private.")]
	internal async Task<T> CallAsync<T>(Func<VertexBpmnClient, Task<T>> call)
	{
		var bearer = Bearer ?? throw new McpException("Anmeldung erforderlich.");
		try
		{
			return await call(new VertexBpmnClient(http, new VertexBpmnClientOptions { BearerToken = bearer.Parameter }));
		}
		catch (HttpRequestException ex)
		{
			throw new McpException(ex.StatusCode switch
			{
				HttpStatusCode.Forbidden => "Berechtigung fehlt.",
				HttpStatusCode.NotFound => "Das Modell wurde nicht gefunden.",
				HttpStatusCode.Conflict => "Die Entwurfsrevision oder der Zustand erlaubt diese Aktion nicht.",
				_ => "Die Modellierungs-API konnte die Anfrage nicht ausführen."
			});
		}
	}
}
