using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public xUnit class fixture.")]
public sealed partial class AiModelRegistryStudioFixture : IAsyncLifetime
{
	private const string Draft = """
		<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:registry-test">
		  <process id="registryInvoice" isExecutable="true">
		    <startEvent id="start"/><userTask id="check" name="Rechnung prüfen"/>
		    <userTask id="approve" name="Freigeben"/><userTask id="pay" name="Zahlung anweisen"/><endEvent id="end"/>
		    <sequenceFlow id="s1" sourceRef="start" targetRef="check"/>
		    <sequenceFlow id="s2" sourceRef="check" targetRef="approve"/>
		    <sequenceFlow id="s3" sourceRef="approve" targetRef="pay"/>
		    <sequenceFlow id="s4" sourceRef="pay" targetRef="end"/>
		  </process>
		</definitions>
		""";

	private readonly ConcurrentQueue<string> _requestedModels = new();
	private WebApplication? _server;

	internal static bool Enabled => Environment.GetEnvironmentVariable("VERTEXBPMN_AI_MODELS_BROWSER") == "1";
	internal LocalStudioE2ETestHost Host { get; } = new();
	internal Uri OllamaEndpoint { get; private set; } = null!;
	// Validation accepts this public literal without DNS. The fixture never sends a probe to it.
	internal static Uri CloudEndpoint { get; } = new("https://8.8.8.8/v1/");
	internal string[] RequestedModels => _requestedModels.ToArray();

	public async ValueTask InitializeAsync()
	{
		if (!Enabled)
		{
			return;
		}
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
		builder.Logging.ClearProviders();
		_server = builder.Build();
		_server.MapPost("/api/chat", RespondToOllamaAsync);
		_server.MapPost("/api/ai-models/connections/{id:guid}/test", ProbeAsync);
		_server.MapFallback("/{**path}", ForwardAsync);
		try
		{
			await _server.StartAsync(TestContext.Current.CancellationToken);
			OllamaEndpoint = new Uri(_server.Urls.Single(), UriKind.Absolute);
			await Host.StartModelingAsync(OllamaEndpoint);
			await SetRegistryFlagAsync(true);
			await SetRoleAsync("Admin");
		}
		catch
		{
			await DisposeAsync();
			throw;
		}
	}

	internal Task<IPage> CreatePageAsync() => Host.CreateRegistryPageAsync();

	internal Task SetRoleAsync(string role) => Host.StartRegistryStudioAsync(role, OllamaEndpoint);

	internal async Task SetRegistryFlagAsync(bool enabled)
	{
		using var client = Host.CreateApiClient();
		using var response = await client.PutAsJsonAsync("api/feature-flags/ai-models", enabled, TestContext.Current.CancellationToken);
		response.EnsureSuccessStatusCode();
	}

	private async Task<IResult> RespondToOllamaAsync(HttpRequest request, CancellationToken token)
	{
		using var body = await JsonDocument.ParseAsync(request.Body, cancellationToken: token);
		_requestedModels.Enqueue(body.RootElement.GetProperty("model").GetString()!);
		var probe = body.RootElement.GetProperty("messages").GetArrayLength() == 1;
		return Results.Json(new { done = true, message = new { role = "assistant", content = probe ? "OK" : Draft } });
	}

	public async ValueTask DisposeAsync()
	{
		try
		{
			if (_server is not null)
			{
				await Host.DisposeAsync();
			}
		}
		finally
		{
			if (_server is not null)
			{
				await _server.DisposeAsync();
				_server = null;
			}
			_forwarder.Dispose();
		}
	}
}
