using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using VertexBPMN.Sdk.AiModels;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

public sealed partial class AiModelRegistryStudioFixture
{
	private readonly HttpClient _forwarder = new(new SocketsHttpHandler
	{
		AllowAutoRedirect = false,
		UseCookies = false,
		UseProxy = false
	});
	private string? _rejectedProbe;
	private int _authenticationProbeCount;
	private byte[]? _expectedKeyDigest;
	private bool _didReceiveExpectedKey;
	internal int AuthenticationProbeCount => Volatile.Read(ref _authenticationProbeCount);
	internal bool DidReceiveExpectedKey => Volatile.Read(ref _didReceiveExpectedKey);

	internal void ExpectPastedKey(string expected)
	{
		Volatile.Write(ref _didReceiveExpectedKey, false);
		Volatile.Write(ref _expectedKeyDigest, SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
	}

	internal async Task RejectCloudProbeAsync(Guid id)
	{
		using var client = Host.CreateApiClient();
		var connection = await client.GetFromJsonAsync<AiModelConnectionInfo>($"api/ai-models/connections/{id:D}", TestContext.Current.CancellationToken);
		Assert.NotNull(connection);
		Assert.Equal("ApiKey", connection.Kind);
		Assert.Equal(CloudEndpoint, new Uri(connection.BaseUrl));
		Volatile.Write(ref _rejectedProbe, id.ToString("D"));
	}

	private async Task ProbeAsync(Guid id, HttpContext context)
	{
		// Local probes traverse the real API and adapter. The single armed cloud probe substitutes
		// the public API result; no public provider is contacted by this browser fixture.
		var endpoint = new Uri(Host.ApiBaseAddress, $"api/ai-models/connections/{id:D}");
		using var lookup = new HttpRequestMessage(HttpMethod.Get, endpoint);
		lookup.Headers.TryAddWithoutValidation("Authorization", context.Request.Headers.Authorization.ToString());
		using var response = await _forwarder.SendAsync(lookup, context.RequestAborted);
		if (!response.IsSuccessStatusCode)
		{
			context.Response.StatusCode = (int)response.StatusCode;
			return;
		}
		var connection = await response.Content.ReadFromJsonAsync<AiModelConnectionInfo>(context.RequestAborted);
		if (connection?.Kind == "LocalEndpoint" && new Uri(connection.BaseUrl) == OllamaEndpoint)
		{
			await ForwardAsync(context);
			return;
		}
		var armedId = Volatile.Read(ref _rejectedProbe);
		if (connection?.Kind == "ApiKey" && id.ToString("D") == armedId &&
			Interlocked.CompareExchange(ref _rejectedProbe, null, armedId) == armedId)
		{
			Interlocked.Increment(ref _authenticationProbeCount);
			await context.Response.WriteAsJsonAsync(new AiModelTestResult("Authentication", 1, DateTime.UtcNow, null), context.RequestAborted);
			return;
		}
		context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
	}

	private async Task ForwardAsync(HttpContext context)
	{
		var incoming = context.Request;
		var endpoint = new UriBuilder(Host.ApiBaseAddress)
		{
			Path = incoming.Path.ToUriComponent(),
			Query = incoming.QueryString.ToUriComponent()
		}.Uri;
		using var request = new HttpRequestMessage(new HttpMethod(incoming.Method), endpoint);
		foreach (var header in new[] { "Authorization", "Accept", "X-Tenant-Id" })
		{
			if (incoming.Headers.TryGetValue(header, out var value))
			{
				request.Headers.TryAddWithoutValidation(header, value.ToArray());
			}
		}
		if (context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
		{
			await ObserveKeyWriteAsync(incoming, context.RequestAborted);
			request.Content = new StreamContent(incoming.Body);
			if (MediaTypeHeaderValue.TryParse(incoming.ContentType, out var type))
			{
				request.Content.Headers.ContentType = type;
			}
		}
		using var response = await _forwarder.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
		context.Response.StatusCode = (int)response.StatusCode;
		context.Response.ContentType = response.Content.Headers.ContentType?.ToString();
		await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
	}

	private async Task ObserveKeyWriteAsync(HttpRequest request, CancellationToken token)
	{
		if (!request.Path.StartsWithSegments("/api/ai-models/connections", StringComparison.Ordinal, out var suffix))
		{
			return;
		}
		var create = HttpMethods.IsPost(request.Method) && !suffix.HasValue;
		var replaceKey = HttpMethods.IsPut(request.Method) && suffix.Value?.EndsWith("/key", StringComparison.Ordinal) == true;
		if ((!create && !replaceKey) || Interlocked.Exchange(ref _expectedKeyDigest, null) is not { } expected)
		{
			return;
		}
		// The threshold equals the limit, so the synthetic request stays in memory during inspection.
		const int maximumBytes = 65536;
		request.EnableBuffering(bufferThreshold: maximumBytes, bufferLimit: maximumBytes);
		using var payload = await JsonDocument.ParseAsync(request.Body, cancellationToken: token);
		request.Body.Position = 0;
		if (payload.RootElement.TryGetProperty("apiKey", out var property) && property.GetString() is { } key)
		{
			var actual = SHA256.HashData(Encoding.UTF8.GetBytes(key));
			Volatile.Write(ref _didReceiveExpectedKey, CryptographicOperations.FixedTimeEquals(expected, actual));
		}
	}
}
