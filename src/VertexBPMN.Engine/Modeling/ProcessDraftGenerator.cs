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
	private static readonly string ServiceDecisionInstructions = ReadInstructions("service-decision-v1");
	private static readonly string DecisionInstructions = ReadInstructions("binary-decision-v1");

	public async Task<GeneratedProcessDraft> GenerateAsync(string description, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var settings = options.Value;
		if (string.IsNullOrWhiteSpace(description) || description.Length > settings.MaxDescriptionLength)
		{
			return Invalid("MODEL-DESCRIPTION", "Eine Beschreibung innerhalb des Zeichenlimits eingeben.", 0);
		}
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		deadline.CancelAfter(settings.GenerationTimeout);
		string? previous = null;
		IReadOnlyList<ValidationDiagnostic> diagnostics = [];
		var attempt = 0;
		while (true)
		{
			try
			{
				deadline.Token.ThrowIfCancellationRequested();
				var data = JsonSerializer.Serialize(new
				{
					description,
					previousXml = previous,
					diagnostics = diagnostics.Select(d => new { code = d.Code, elementId = d.ElementId, message = d.Message })
				});
				string xml;
				if (attempt == 1 && settings.EnableServiceDecisionRepair && ServiceDecisionRepair.HasNumericCriterion(description))
				{
					var plan = await client.CompleteJsonAsync(ServiceDecisionInstructions, JsonSerializer.Serialize(new { description }), deadline.Token);
					xml = ServiceDecisionRepair.ToBpmn(plan, description, limits) ?? previous ?? string.Empty;
				}
				else if (attempt == 1 && previous is not null && BinaryDecisionRepair.AppliesTo(previous, diagnostics, limits, deadline.Token))
				{
					var plan = await client.CompleteJsonAsync(DecisionInstructions, JsonSerializer.Serialize(new { description }), deadline.Token);
					xml = BinaryDecisionRepair.ToBpmn(plan, limits) ?? previous;
				}
				else
				{
					xml = await client.CompleteAsync(Instructions, data, deadline.Token);
				}
				var draft = await EvaluateAsync(xml, attempt, deadline.Token);
				LogOutcome(logger, PromptVersion, attempt, draft.Status);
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
				return Invalid("MODEL-LLM-TIMEOUT", "Das lokale Sprachmodell hat das Zeitlimit überschritten.", attempt);
			}
			catch (ModelingProviderException)
			{
				return Invalid("MODEL-LLM-UNAVAILABLE", "Das lokale Sprachmodell ist nicht verfügbar.", attempt);
			}
		}
	}

	private async Task<GeneratedProcessDraft> EvaluateAsync(string xml, int attempt, CancellationToken token)
	{
		var (document, syntaxError) = ModelingXmlReader.Read(xml, limits, token);
		var samples = new Dictionary<string, object>(StringComparer.Ordinal);
		if ((syntaxError ?? GeneratedModelPolicy.Check(document!, samples)) is { } rejected)
		{
			return new(null, [rejected], attempt, PromptVersion, client.ModelVersion);
		}
		var diagnostics = await validator.ValidateAsync(xml, samples, token);
		if (diagnostics.Any(d => d.Code != "MODEL-SERVICE-UNBOUND"))
		{
			return new(null, diagnostics, attempt, PromptVersion, client.ModelVersion);
		}
		var diagram = layout.Apply(xml, token);
		return diagram.Diagnostics.Count == 0
			? new(diagram.Xml, diagnostics, attempt, PromptVersion, client.ModelVersion)
			: new(null, diagram.Diagnostics, attempt, PromptVersion, client.ModelVersion);
	}

	private GeneratedProcessDraft Invalid(string code, string hint, int attempt)
	{
		LogOutcome(logger, PromptVersion, attempt, code);
		return new(null, [new ValidationDiagnostic(code, ValidationSeverity.Error, hint, Category: "Generation")], attempt, PromptVersion, client.ModelVersion);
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
