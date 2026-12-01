using System.Security.Claims;
using System.Xml.Linq;
using VertexBPMN.Domain.Model.Bpmn;

namespace VertexBPMN.Engine.Modeling;

public sealed class ProcessModelAnalysis(ProcessModelDraftService drafts, ModelingXmlLimits limits)
{
	private static readonly XNamespace Bpmn = ModelingXmlReader.Bpmn;

	public async Task<IReadOnlyList<ValidationDiagnostic>> AnalyzeAsync(ClaimsPrincipal caller, Guid id, CancellationToken token)
	{
		var draft = await drafts.GetAsync(caller, id, token);
		return draft.Xml is null ? await drafts.ValidateAsync(caller, id, token) : Analyze(draft.Xml, limits, token);
	}

	internal static IReadOnlyList<ValidationDiagnostic> Analyze(string xml, ModelingXmlLimits limits, CancellationToken token)
	{
		var (model, error) = DraftModelValidation.ReadSemanticXml(xml, limits, token);
		if (error is { } invalid)
		{
			return [invalid];
		}
		var findings = new List<ValidationDiagnostic>();
		foreach (var scope in model!.Descendants().Where(e => e.Name == Bpmn + "process" || e.Name == Bpmn + "subProcess"))
		{
			token.ThrowIfCancellationRequested();
			var flows = scope.Elements(Bpmn + "sequenceFlow").ToArray();
			var outgoing = flows.ToLookup(f => (string?)f.Attribute("sourceRef"), StringComparer.Ordinal);
			var incoming = flows.ToLookup(f => (string?)f.Attribute("targetRef"), StringComparer.Ordinal);
			var reachableEnds = new HashSet<string>(StringComparer.Ordinal);
			var queue = new Queue<string>(scope.Elements(Bpmn + "endEvent").Attributes("id").Select(a => a.Value));
			while (queue.TryDequeue(out var current))
			{
				if (!reachableEnds.Add(current))
				{
					continue;
				}
				foreach (var source in incoming[current].Attributes("sourceRef"))
				{
					queue.Enqueue(source.Value);
				}
			}
			foreach (var node in scope.Elements().Where(ProcessModelValidator.IsNode))
			{
				if ((string?)node.Attribute("id") is not { } id)
				{
					continue;
				}
				if (!reachableEnds.Contains(id))
				{
					findings.Add(Finding("ANALYSIS-DEAD-END", id, "Von diesem Element führt kein Sequenzpfad zu einem Endereignis."));
				}
				if (node.Name == Bpmn + "serviceTask" && !HasErrorHandler(node))
				{
					findings.Add(Finding("ANALYSIS-SERVICE-ERROR", id, "Eine Fehlerbehandlung für die Serviceaufgabe vorsehen."));
				}
				if (node.Name == Bpmn + "exclusiveGateway")
				{
					CheckDecision(node, outgoing[id].ToArray(), findings);
				}
			}
		}
		return findings;
	}

	private static bool HasErrorHandler(XElement node) => node.AncestorsAndSelf().Any(element =>
		element.Parent is { } scope && element.Attribute("id") is { } id && (
			scope.Elements(Bpmn + "boundaryEvent").Any(e => (string?)e.Attribute("attachedToRef") == id.Value && e.Element(Bpmn + "errorEventDefinition") is not null) ||
			scope.Elements(Bpmn + "subProcess").Where(p => (string?)p.Attribute("triggeredByEvent") is "true" or "1")
				.Elements(Bpmn + "startEvent").Any(e => e.Element(Bpmn + "errorEventDefinition") is not null)));

	private static void CheckDecision(XElement gateway, XElement[] flows, List<ValidationDiagnostic> findings)
	{
		if (flows.Length < 2)
		{
			return;
		}
		var branches = flows.Where(f => (string?)f.Attribute("id") != (string?)gateway.Attribute("default")).ToArray();
		var id = (string)gateway.Attribute("id")!;
		var expressions = branches.Select(f => f.Element(Bpmn + "conditionExpression")?.Value.Trim()).ToArray();
		if (expressions.Any(string.IsNullOrWhiteSpace))
		{
			findings.Add(Finding("ANALYSIS-GATEWAY-CONDITION", id, "Für jeden Entscheidungszweig eine Bedingung oder einen Standardfluss festlegen."));
		}
		if (expressions.Where(e => !string.IsNullOrWhiteSpace(e)).GroupBy(e => e, StringComparer.Ordinal).Any(group => group.Count() > 1))
		{
			findings.Add(Finding("ANALYSIS-AMBIGUOUS", id, "Mehrere Entscheidungszweige haben dieselbe Bedingung."));
		}
	}

	private static ValidationDiagnostic Finding(string code, string id, string message) => new(code, ValidationSeverity.Warning, message, id, "Analysis");
}
