using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Linq;
using System.Text.RegularExpressions;

namespace VertexBPMN.Engine.Modeling;

internal static partial class AutomationGraph
{
	internal const string Version = "automation-graph-v1";
	private static readonly XNamespace Bpmn = ModelingXmlReader.Bpmn;
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
	{
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		AllowDuplicateProperties = false
	};

	internal static string? ToBpmn(string json, ModelingXmlLimits limits)
	{
		if (Encoding.UTF8.GetByteCount(json) > limits.MaxBytes)
		{
			return null;
		}
		try
		{
			var plan = JsonSerializer.Deserialize<Graph>(json, Json);
			if (plan is not { Nodes.Length: > 0, Flows.Length: > 0 } || plan.Nodes.Length + plan.Flows.Length > limits.MaxElements)
			{
				return null;
			}
			var process = new XElement(Bpmn + "process", new XAttribute("id", "Process"), new XAttribute("isExecutable", true));
			var nodes = new Dictionary<string, XElement>(StringComparer.Ordinal);
			foreach (var row in plan.Nodes)
			{
				if (Node(row) is not { } node || !nodes.TryAdd(row[0], node))
				{
					return null;
				}
				process.Add(node);
			}
			for (var i = 0; i < plan.Flows.Length; i++)
			{
				if (Flow(plan.Flows[i], i, nodes) is not { } flow)
				{
					return null;
				}
				process.Add(flow);
			}
			return new XElement(Bpmn + "definitions", new XAttribute("targetNamespace", "urn:vertexbpmn:modeling"), process)
				.ToString(SaveOptions.DisableFormatting);
		}
		catch (Exception error) when (error is JsonException or XmlException or ArgumentException)
		{
			return null;
		}
	}

	private static XElement? Flow(string[] row, int index, Dictionary<string, XElement> nodes)
	{
		if (row is not ({ Length: 2 } or { Length: 4 }) || row.Any(string.IsNullOrWhiteSpace) ||
			!nodes.TryGetValue(row[0], out var source) || !nodes.TryGetValue(row[1], out var target))
		{
			return null;
		}
		var id = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"F_{index}");
		var flow = new XElement(Bpmn + "sequenceFlow", new XAttribute("id", id),
			new XAttribute("sourceRef", source.Attribute("id")!.Value), new XAttribute("targetRef", target.Attribute("id")!.Value));
		if (row.Length == 4)
		{
			if (source.Name != Bpmn + "exclusiveGateway")
			{
				return null;
			}
			flow.SetAttributeValue("name", row[2]);
			if (row[3] == "default")
			{
				if (source.Attribute("default") is not null)
				{
					return null;
				}
				source.SetAttributeValue("default", id);
			}
			else
			{
				flow.Add(new XElement(Bpmn + "conditionExpression", row[3]));
			}
		}
		return flow;
	}

	private static XElement? Node(string[]? row)
	{
		if (row is not ({ Length: 3 } or { Length: 4 }) || row.Any(string.IsNullOrWhiteSpace) || !Identifier().IsMatch(row[0]))
		{
			return null;
		}
		var type = row[1] switch
		{
			"start" or "email" or "timer" => "startEvent",
			"end" => "endEvent",
			"task" => "serviceTask",
			"user" => "userTask",
			"xor" => "exclusiveGateway",
			"and" => "parallelGateway",
			_ => null
		};
		if (type is null || row[1] == "timer" != (row.Length == 4))
		{
			return null;
		}
		var node = new XElement(Bpmn + type, new XAttribute("id", "N_" + row[0]), new XAttribute("name", row[2]));
		if (row[1] == "timer")
		{
			if (!Schedule().IsMatch(row[3]))
			{
				return null;
			}
			node.Add(new XElement(Bpmn + "timerEventDefinition", new XElement(Bpmn + "timeCycle", row[3])));
		}
		else if (row[1] == "email")
		{
			node.Add(new XElement(Bpmn + "messageEventDefinition"));
		}
		return node;
	}

	internal static bool IsTriggerElement(XElement element)
	{
		if (element.HasAttributes)
		{
			return false;
		}
		return element.Name.LocalName switch
		{
			"messageEventDefinition" => element.Parent?.Name == Bpmn + "startEvent" && !element.Nodes().Any(),
			"timerEventDefinition" => element.Parent?.Name == Bpmn + "startEvent" &&
				element.Nodes().ToArray() is [XElement child] && child.Name == Bpmn + "timeCycle",
			"timeCycle" => element.Parent?.Name == Bpmn + "timerEventDefinition" && !element.HasElements && Schedule().IsMatch(element.Value),
			_ => false
		};
	}

	[GeneratedRegex(@"\A[a-zA-Z0-9_]{1,48}\z", RegexOptions.CultureInvariant, 100)]
	private static partial Regex Identifier();

	[GeneratedRegex(@"\A(?:[0-5]?[0-9]) (?:[01]?[0-9]|2[0-3]) \* \* (?:\*|[0-7])\z", RegexOptions.CultureInvariant, 100)]
	internal static partial Regex Schedule();

	private sealed record Graph(string[][] Nodes, string[][] Flows);
}
