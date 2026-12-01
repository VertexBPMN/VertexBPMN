using System.Xml;
using System.Xml.Linq;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Exceptions;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Domain.Model.Bpmn;

namespace VertexBPMN.Engine.Modeling;

public sealed class ProcessModelValidator(IBpmnParser parser, ISimulationService simulator, ModelingXmlLimits limits)
{
	private static readonly XNamespace Bpmn = ModelingXmlReader.Bpmn;

	public Task<IReadOnlyList<ValidationDiagnostic>> ValidateAsync(string xml, CancellationToken cancellationToken) =>
		ValidateAsync(xml, new Dictionary<string, object>(StringComparer.Ordinal), cancellationToken);

	internal async Task<IReadOnlyList<ValidationDiagnostic>> ValidateAsync(string xml, Dictionary<string, object> sampleVariables, CancellationToken cancellationToken)
	{
		var (document, syntaxError) = ModelingXmlReader.Read(xml, limits, cancellationToken);
		if (syntaxError is { } error)
		{
			return [error];
		}
		var root = document!.Root!;
		var processes = root.Elements(Bpmn + "process").Take(2).ToArray();
		if (root.Name != Bpmn + "definitions" || processes.Length != 1)
		{
			return [Issue("MODEL-PROCESS", "Structure", "Genau einen BPMN-Prozess in definitions angeben.")];
		}
		var process = processes[0];
		var structure = CheckStructure(root, process);
		if (structure.Count > 0)
		{
			return structure;
		}

		BpmnModel model;
		try
		{
			model = await parser.ParseAsync(xml, cancellationToken);
		}
		catch (Exception ex) when (ex is XmlException or SecurityException or BpmnParseException or BpmnValidationException or ArgumentException)
		{
			return [Issue("MODEL-PARSE", "Structure", "BPMN-Inhalt und unterstützte Attribute prüfen.", Id(process))];
		}
		var semantics = CheckSemantics(process, model);
		if (semantics.Count > 0)
		{
			return semantics;
		}
		return await RehearseAsync(xml, process, sampleVariables, cancellationToken);
	}

	private static List<ValidationDiagnostic> CheckStructure(XElement root, XElement process)
	{
		var issues = new List<ValidationDiagnostic>();
		var ids = new HashSet<string>(StringComparer.Ordinal);
		foreach (var element in root.DescendantsAndSelf())
		{
			if (element.Attribute("id") is { } id && !ids.Add(id.Value))
			{
				issues.Add(Issue("MODEL-ID-DUPLICATE", "Structure", "Jedem Element eine eindeutige ID geben.", id.Value));
			}
		}
		foreach (var scope in Scopes(process))
		{
			var nodes = scope.Elements().Where(IsNode).ToArray();
			var nodeIds = nodes.Select(Id).ToHashSet(StringComparer.Ordinal);
			var flows = scope.Elements(Bpmn + "sequenceFlow").ToArray();
			var ends = nodes.Where(n => n.Name == Bpmn + "endEvent").Select(Id).ToHashSet(StringComparer.Ordinal);
			var starts = nodes.Where(n => n.Name == Bpmn + "startEvent").Select(Id).ToHashSet(StringComparer.Ordinal);
			foreach (var flow in flows.Where(f => ends.Contains((string?)f.Attribute("sourceRef")) || starts.Contains((string?)f.Attribute("targetRef"))))
			{
				issues.Add(Issue("MODEL-EVENT-DIRECTION", "Structure", "Start nur als Quelle und Ende nur als Ziel verwenden.", Id(flow)));
			}
			if (nodes.Concat(flows).Append(scope).Any(element => string.IsNullOrWhiteSpace(Id(element))))
			{
				issues.Add(Issue("MODEL-ID-MISSING", "Structure", "Dem Prozesselement eine ID geben.", Id(scope)));
			}
			foreach (var flow in flows.Where(f => !nodeIds.Contains((string?)f.Attribute("sourceRef")) || !nodeIds.Contains((string?)f.Attribute("targetRef"))))
			{
				issues.Add(Issue("DEP-FLOW-ENDPOINT", "Structure", "Quelle und Ziel im selben Prozessbereich verbinden.", Id(flow)));
			}
			var invalidDefaults = nodes.Where(n => n.Attribute("default") is not null &&
				!flows.Any(f => Id(f) == (string?)n.Attribute("default") && (string?)f.Attribute("sourceRef") == Id(n)));
			foreach (var gateway in invalidDefaults)
			{
				issues.Add(Issue("MODEL-DEFAULT-REF", "Structure", "Einen ausgehenden Fluss als Standard angeben.", Id(gateway)));
			}
		}
		return issues;
	}

	private static List<ValidationDiagnostic> CheckSemantics(XElement process, BpmnModel model)
	{
		var issues = BpmnDeploymentValidator.Validate(model).Select(d => Issue(d.Code, "Semantics",
			d.Code switch
			{
				"DEP-GATEWAY-CONDITION" => "Für den Zweig eine Bedingung oder einen Standardfluss festlegen.",
				"DEP-UNREACHABLE-NODE" => "Das Element mit einem vom Start erreichbaren Pfad verbinden.",
				_ => "Ein- und ausgehende Sequenzflüsse prüfen."
			}, d.ElementId)).ToList();
		foreach (var scope in Scopes(process))
		{
			var nodes = scope.Elements().Where(IsNode).ToArray();
			if (!nodes.Any(n => n.Name == Bpmn + "startEvent"))
			{
				issues.Add(Issue("MODEL-START", "Semantics", "Ein Startereignis ergänzen.", Id(scope)));
			}
			var flows = scope.Elements(Bpmn + "sequenceFlow").ToArray();
			var sources = flows.Select(f => (string)f.Attribute("sourceRef")!).ToHashSet(StringComparer.Ordinal);
			var predecessors = flows.ToLookup(f => (string)f.Attribute("targetRef")!, f => (string)f.Attribute("sourceRef")!, StringComparer.Ordinal);
			var queue = new Queue<string>(nodes.Where(n => n.Name == Bpmn + "endEvent").Select(n => Id(n)!));
			var canFinish = new HashSet<string>(StringComparer.Ordinal);
			while (queue.TryDequeue(out var current))
			{
				if (canFinish.Add(current))
				{
					foreach (var source in predecessors[current])
					{
						queue.Enqueue(source);
					}
				}
			}
			foreach (var node in nodes.Where(n => n.Name != Bpmn + "endEvent"))
			{
				var id = Id(node)!;
				if (!sources.Contains(id))
				{
					issues.Add(Issue("MODEL-OUTGOING", "Semantics", "Einen ausgehenden Sequenzfluss ergänzen.", id));
				}
				else if (!canFinish.Contains(id))
				{
					issues.Add(Issue("MODEL-DEAD-END", "Semantics", "Einen Pfad zu einem Endereignis vorsehen.", id));
				}
			}
		}
		return issues;
	}

	private async Task<IReadOnlyList<ValidationDiagnostic>> RehearseAsync(string xml, XElement process, Dictionary<string, object> sampleVariables, CancellationToken cancellationToken)
	{
		// Simulation abstracts service handlers. Model review must still block every unbound task, including untaken branches.
		var unbound = process.Descendants(Bpmn + "serviceTask")
			.Where(task => string.IsNullOrWhiteSpace((string?)task.Attribute("implementation")))
			.Select(task => Issue("MODEL-SERVICE-UNBOUND", "DryRun", "Vor der Freigabe den Service Task fachlich ersetzen oder eine geprüfte Implementierung anbinden.", Id(task))).ToArray();
		if (unbound.Length > 0)
		{
			return unbound;
		}
		try
		{
			var result = await simulator.SimulateAsync(new SimulationRequest { BpmnXml = xml, Variables = sampleVariables }, cancellationToken);
			return result.Completed ? [] : [Issue("MODEL-RUN-INCOMPLETE", "DryRun",
				"Zusammenführungen und Schleifen prüfen. Der Probelauf konnte den Prozess nicht abschließen.",
				result.Steps.LastOrDefault()?.ActivityId ?? Id(process))];
		}
		catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentException or FormatException)
		{
			return [Issue("MODEL-RUN-BLOCKED", "DryRun", "Bedingungen, Standardflüsse und ausführbare Schritte prüfen.", Id(process))];
		}
	}

	private static IEnumerable<XElement> Scopes(XElement process) => process.Descendants(Bpmn + "subProcess").Prepend(process);

	internal static bool IsNode(XElement element) => element.Name.Namespace == Bpmn && element.Name.LocalName is
		"startEvent" or "endEvent" or "userTask" or "serviceTask" or "exclusiveGateway" or "parallelGateway" or "subProcess";

	private static string? Id(XElement element) => (string?)element.Attribute("id");

	private static ValidationDiagnostic Issue(string code, string stage, string hint, string? id = null) =>
		new(code, ValidationSeverity.Error, hint, id, stage);
}
