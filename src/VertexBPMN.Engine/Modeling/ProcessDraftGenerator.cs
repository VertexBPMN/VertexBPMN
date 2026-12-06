using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Domain.Model.Bpmn;

namespace VertexBPMN.Engine.Modeling;

public sealed partial class ProcessDraftGenerator(IModelingLlmClient client, ProcessModelValidator validator, ProcessDiagramLayout layout,
	ModelingXmlLimits limits, IOptions<ModelingOptions> options, ILogger<ProcessDraftGenerator> logger)
{
	internal const string PromptVersion = "generate-v2";
	private static readonly string Instructions = ReadInstructions(PromptVersion);
	private static readonly string AutomationInstructions = ReadInstructions(AutomationGraph.Version);
	private static readonly string FlowInstructions = ReadInstructions("decision-flows-v1");
	private static readonly string ServiceDecisionInstructions = ReadInstructions("service-decision-v1");
	private static readonly string DecisionInstructions = ReadInstructions("binary-decision-v1");

	public Task<GeneratedProcessDraft> GenerateAsync(string description, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var settings = options.Value;
		var version = settings.EnableAutomationGraph ? AutomationGraph.Version : PromptVersion;
		if (string.IsNullOrWhiteSpace(description) || description.Length > settings.MaxDescriptionLength)
		{
			return Task.FromResult(Invalid("MODEL-DESCRIPTION", "Eine Beschreibung innerhalb des Zeichenlimits eingeben.", 0, version));
		}
		return GenerateWithinDeadlineAsync(description, settings, version, cancellationToken);
	}

	private async Task<GeneratedProcessDraft> GenerateWithinDeadlineAsync(string description, ModelingOptions settings, string version, CancellationToken cancellationToken)
	{
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		deadline.CancelAfter(settings.GenerationTimeout);
		string? previous = null;
		string? previousPlan = null;
		IReadOnlyList<ValidationDiagnostic> diagnostics = [];
		var attempt = 0;
		while (true)
		{
			try
			{
				deadline.Token.ThrowIfCancellationRequested();
				var feedback = diagnostics.Select(d => new { code = d.Code, elementId = d.ElementId, message = d.Message });
				string xml;
				if (attempt == 1 && settings.EnableServiceDecisionRepair && ServiceDecisionRepair.HasNumericCriterion(description))
				{
					xml = await NumericDecisionAsync(description, deadline.Token) ?? previous ?? string.Empty;
				}
				else if (settings.EnableAutomationGraph && attempt == 1 && previous is not null &&
					DecisionFlowRepair.From(previous, diagnostics, limits, deadline.Token) is { } repair)
				{
					var answer = await client.CompleteJsonAsync(FlowInstructions, repair.Request(description), deadline.Token);
					xml = repair.Apply(answer, limits) ?? previous;
				}
				else if (settings.EnableAutomationGraph)
				{
					var request = JsonSerializer.Serialize(new { description, previousPlan, diagnostics = feedback });
					var plan = await client.CompleteJsonAsync(AutomationInstructions, request, deadline.Token);
					previousPlan = plan.Length <= Math.Min(limits.MaxBytes, settings.MaxDescriptionLength) ? plan : null;
					xml = AutomationGraph.ToBpmn(plan, limits) ?? string.Empty;
				}
				else if (attempt == 1 && previous is not null && BinaryDecisionRepair.AppliesTo(previous, diagnostics, limits, deadline.Token))
				{
					xml = await BinaryDecisionAsync(description, deadline.Token) ?? previous;
				}
				else
				{
					var request = JsonSerializer.Serialize(new { description, previousXml = previous, diagnostics = feedback });
					xml = await client.CompleteAsync(Instructions, request, deadline.Token);
				}
				var draft = await EvaluateAsync(xml, attempt, version, deadline.Token);
				LogOutcome(logger, version, attempt, draft.Status);
				if (draft.Xml is not null || attempt >= settings.MaxRepairAttempts)
				{
					return draft;
				}
				diagnostics = draft.Diagnostics;
				previous = xml.Length <= limits.MaxBytes ? xml : null;
				attempt++;
			}
			catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
			{
				return Invalid("MODEL-LLM-TIMEOUT", "Das lokale Sprachmodell hat das Zeitlimit überschritten.", attempt, version);
			}
			catch (ModelingProviderException)
			{
				return Invalid("MODEL-LLM-UNAVAILABLE", "Das lokale Sprachmodell ist nicht verfügbar.", attempt, version);
			}
		}
	}

	private async Task<string?> NumericDecisionAsync(string description, CancellationToken token) =>
		ServiceDecisionRepair.ToBpmn(await client.CompleteJsonAsync(ServiceDecisionInstructions, JsonSerializer.Serialize(new { description }), token), description, limits);

	private async Task<string?> BinaryDecisionAsync(string description, CancellationToken token) =>
		BinaryDecisionRepair.ToBpmn(await client.CompleteJsonAsync(DecisionInstructions, JsonSerializer.Serialize(new { description }), token), limits);

	private async Task<GeneratedProcessDraft> EvaluateAsync(string xml, int attempt, string version, CancellationToken token)
	{
		if (version == AutomationGraph.Version && xml.Length == 0)
		{
			return Invalid("MODEL-GRAPH-FORMAT", "Vollständige nodes- und flows-Arrays mit gültigen IDs, Typen und Flussverweisen liefern.", attempt, version);
		}
		var (document, syntaxError) = ModelingXmlReader.Read(xml, limits, token);
		var samples = new Dictionary<string, object>(StringComparer.Ordinal);
		if ((syntaxError ?? GeneratedModelPolicy.Check(document!, samples,
			version == AutomationGraph.Version ? AutomationGraph.IsTriggerElement : null)) is { } rejected)
		{
			return new(null, [rejected], attempt, version, client.ModelVersion);
		}
		var diagnostics = await validator.ValidateAsync(xml, samples, token);
		if (diagnostics.Any(d => d.Code != "MODEL-SERVICE-UNBOUND"))
		{
			return new(null, diagnostics, attempt, version, client.ModelVersion);
		}
		var diagram = layout.Apply(xml, token);
		return diagram.Diagnostics.Count == 0
			? new(diagram.Xml, diagnostics, attempt, version, client.ModelVersion)
			: new(null, diagram.Diagnostics, attempt, version, client.ModelVersion);
	}

	private GeneratedProcessDraft Invalid(string code, string hint, int attempt, string version)
	{
		LogOutcome(logger, version, attempt, code);
		return new(null, [new ValidationDiagnostic(code, ValidationSeverity.Error, hint, Category: "Generation")], attempt, version, client.ModelVersion);
	}

	private static string ReadInstructions(string resource)
	{
		using var stream = typeof(ProcessDraftGenerator).Assembly.GetManifestResourceStream($"VertexBPMN.Engine.Modeling.Prompts.{resource}.txt")
			?? throw new InvalidOperationException("Die versionierte Modellierungsanweisung fehlt.");
		using var reader = new StreamReader(stream);
		return reader.ReadToEnd();
	}

	[LoggerMessage(4010, LogLevel.Information, "BPMN generation {PromptVersion} attempt {Attempt} returned {Status}")]
	private static partial void LogOutcome(ILogger logger, string promptVersion, int attempt, string status);
}
