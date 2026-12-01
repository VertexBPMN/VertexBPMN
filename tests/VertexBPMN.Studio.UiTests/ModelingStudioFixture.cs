using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

using Xunit;

namespace VertexBPMN.Studio.UiTests;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public xUnit fixture.")]
public sealed class ModelingStudioFixture : IAsyncLifetime
{
	private const string Invoice = """
		<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:modeling-test">
		  <process id="invoice" isExecutable="true">
		    <startEvent id="s"/><userTask id="check" name="Rechnung prüfen"/><exclusiveGateway id="threshold" default="direct"/>
		    <userTask id="approve" name="Leitung freigeben"/><endEvent id="paid"/>
		    <sequenceFlow id="start" sourceRef="s" targetRef="check"/><sequenceFlow id="toChoice" sourceRef="check" targetRef="threshold"/>
		    <sequenceFlow id="review" sourceRef="threshold" targetRef="approve"><conditionExpression>amount &gt; 1000</conditionExpression></sequenceFlow>
		    <sequenceFlow id="direct" sourceRef="threshold" targetRef="paid"/><sequenceFlow id="pay" sourceRef="approve" targetRef="paid"/>
		  </process>
		</definitions>
		""";

	internal static bool Enabled => Environment.GetEnvironmentVariable("VERTEXBPMN_MODELING_BROWSER") == "1";
	internal LocalStudioE2ETestHost Host { get; } = new();
	private WebApplication? _inference;

	public async ValueTask InitializeAsync()
	{
		if (!Enabled)
		{
			return;
		}
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
		builder.Logging.ClearProviders();
		_inference = builder.Build();
		_inference.MapPost("/api/chat", RespondAsync);
		try
		{
			await _inference.StartAsync(TestContext.Current.CancellationToken);
			await Host.StartModelingAsync(new Uri(_inference.Urls.Single(), UriKind.Absolute));
		}
		catch
		{
			await DisposeAsync();
			throw;
		}
	}

	private static async Task<IResult> RespondAsync(HttpRequest request, CancellationToken token)
	{
		using var envelope = await JsonDocument.ParseAsync(request.Body, cancellationToken: token);
		var data = envelope.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
		using var message = JsonDocument.Parse(data);
		if (message.RootElement.TryGetProperty("instruction", out var instruction))
		{
			var changes = instruction.GetString() switch
			{
				"Grenze erhöhen" => """[{"kind":"UpdateCondition","elementId":"review","expression":"amount > 5000"}]""",
				"Prüfung ergänzen" => """[{"kind":"CreateGateway","elementId":"fork","processId":"invoice","gatewayType":"parallelGateway"},{"kind":"AddTask","elementId":"second","processId":"invoice","name":"Zusatzprüfung"},{"kind":"ConnectElements","elementId":"extra","sourceId":"fork","targetId":"second"}]""",
				_ => "[]"
			};
			return Results.Json(new { done = true, message = new { content = changes } });
		}
		var description = message.RootElement.GetProperty("description").GetString();
		if (description == "Modellfehler")
		{
			return Results.StatusCode(503);
		}
		var xml = description switch
		{
			"Ungültig" => "<definitions",
			"Serviceaufgabe" => Invoice.Replace("userTask id=\"check\"", "serviceTask id=\"check\"", StringComparison.Ordinal),
			_ => Invoice
		};
		return Results.Json(new { done = true, message = new { content = xml } });
	}

	public async ValueTask DisposeAsync()
	{
		if (!Enabled)
		{
			return;
		}
		await Host.DisposeAsync();
		if (_inference is not null)
		{
			await _inference.DisposeAsync();
			_inference = null;
		}
	}
}
