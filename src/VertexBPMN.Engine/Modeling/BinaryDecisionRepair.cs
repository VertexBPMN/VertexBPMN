using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Linq;
using VertexBPMN.Domain.Model.Bpmn;

namespace VertexBPMN.Engine.Modeling;

internal static class BinaryDecisionRepair
{
	private static readonly XNamespace Bpmn = ModelingXmlReader.Bpmn;
	private static readonly JsonSerializerOptions PlanJson = new(JsonSerializerDefaults.Web)
	{
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		AllowDuplicateProperties = false
	};

	internal static bool AppliesTo(string xml, IReadOnlyList<ValidationDiagnostic> diagnostics, ModelingXmlLimits limits, CancellationToken token)
	{
		if (!diagnostics.Any(d => d.Code is "DEP-GATEWAY-CONDITION" or "DEP-UNREACHABLE-NODE" or "MODEL-OUTGOING" or
			"MODEL-DEAD-END" or "DEP-FLOW-ENDPOINT" or "MODEL-DEFAULT-REF" or "MODEL-ID-DUPLICATE"))
		{
			return false;
		}
		var (document, _) = ModelingXmlReader.Read(xml, limits, token);
		var nodes = document?.Root?.Element(Bpmn + "process")?.Elements().ToArray();
		if (nodes?.Any(n => n.Name.Namespace != Bpmn || n.Name.LocalName is not
			("exclusiveGateway" or "startEvent" or "endEvent" or "userTask" or "sequenceFlow")) != false)
		{
			return false;
		}
		var gateways = nodes.Where(n => n.Name == Bpmn + "exclusiveGateway").ToArray();
		return gateways.Length == 1 && nodes.Count(n => n.Name == Bpmn + "startEvent") == 1 &&
			nodes.Count(n => n.Name == Bpmn + "endEvent") == 1 &&
			nodes.Count(n => n.Name == Bpmn + "sequenceFlow" &&
				(string?)n.Attribute("sourceRef") == (string?)gateways[0].Attribute("id")) <= 2;
	}

	internal static string? ToBpmn(string json, ModelingXmlLimits limits)
	{
		if (json.Length > limits.MaxBytes || Encoding.UTF8.GetByteCount(json) > limits.MaxBytes)
		{
			return null;
		}
		try
		{
			var plan = JsonSerializer.Deserialize<DecisionPlan>(json, PlanJson);
			if (plan is not { Before: not null, WhenTrue: not null, WhenFalse: not null, After: not null } ||
				string.IsNullOrWhiteSpace(plan.Question) || string.IsNullOrWhiteSpace(plan.Condition) ||
				plan.Condition.Trim() is "true" or "false" || (plan.WhenTrue.Length == 0 && plan.WhenFalse.Length == 0))
			{
				return null;
			}
			var tasks = plan.Before.Concat(plan.WhenTrue).Concat(plan.WhenFalse).Concat(plan.After);
			var taskCount = plan.Before.Length + plan.WhenTrue.Length + plan.WhenFalse.Length + plan.After.Length;
			if (taskCount > limits.MaxElements || tasks.Any(string.IsNullOrWhiteSpace))
			{
				return null;
			}
			return BuildProcess(plan);
		}
		catch (Exception error) when (error is JsonException or XmlException or ArgumentException)
		{
			return null;
		}
	}

	internal static string BuildProcess(DecisionPlan plan, ServiceDecisionLabels? service = null)
	{
		var process = new XElement(Bpmn + "process", new XAttribute("id", "Process_1"), new XAttribute("isExecutable", true));
		var taskNumber = 0;
		var flowNumber = 0;
		XElement AddFlow(string from, string to)
		{
			var flow = new XElement(Bpmn + "sequenceFlow", new XAttribute("id", $"Flow_{++flowNumber}"),
				new XAttribute("sourceRef", from), new XAttribute("targetRef", to));
			process.Add(flow);
			return flow;
		}
		string AddTasksBefore(string[] names, string target)
		{
			for (var index = names.Length - 1; index >= 0; index--)
			{
				var id = $"Task_{++taskNumber}";
				process.Add(new XElement(Bpmn + (service is null ? "userTask" : "serviceTask"), new XAttribute("id", id), new XAttribute("name", names[index])));
				AddFlow(id, target);
				target = id;
			}
			return target;
		}

		var gateway = new XElement(Bpmn + "exclusiveGateway", new XAttribute("id", "Decision"), new XAttribute("name", plan.Question));
		var start = new XElement(Bpmn + "startEvent", new XAttribute("id", "Start"));
		var end = new XElement(Bpmn + "endEvent", new XAttribute("id", "End"));
		process.Add(start, gateway, end);
		if (service is not null)
		{
			start.SetAttributeValue("name", service.Start);
			end.SetAttributeValue("name", service.EndPositive);
			process.Add(new XElement(Bpmn + "endEvent", new XAttribute("id", "EndDefault"), new XAttribute("name", service.EndNegative)));
		}
		AddFlow("Start", AddTasksBefore(plan.Before, "Decision"));
		var continuation = AddTasksBefore(plan.After, "End");
		var yes = AddFlow("Decision", AddTasksBefore(plan.WhenTrue, continuation));
		yes.SetAttributeValue("name", service?.Positive);
		yes.Add(new XElement(Bpmn + "conditionExpression", plan.Condition));
		var otherwise = AddFlow("Decision", AddTasksBefore(plan.WhenFalse, service is null ? continuation : "EndDefault"));
		otherwise.SetAttributeValue("name", service?.Negative);
		gateway.SetAttributeValue("default", otherwise.Attribute("id")!.Value);
		return new XElement(Bpmn + "definitions", new XAttribute("targetNamespace", "urn:vertexbpmn:modeling"), process)
			.ToString(SaveOptions.DisableFormatting);
	}

	internal sealed record ServiceDecisionLabels(string Start, string EndPositive, string EndNegative, string Positive, string Negative);

	internal sealed record DecisionPlan(string[] Before, string Question, string Condition, string[] WhenTrue, string[] WhenFalse, string[] After);
}
