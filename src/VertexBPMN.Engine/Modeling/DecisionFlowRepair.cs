using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using VertexBPMN.Domain.Model.Bpmn;

namespace VertexBPMN.Engine.Modeling;

internal sealed class DecisionFlowRepair
{
	private static readonly XNamespace Bpmn = ModelingXmlReader.Bpmn;
	private readonly XDocument _document;
	private readonly Dictionary<string, XElement> _missing;
	private readonly Dictionary<string, XElement> _nodes;

	private DecisionFlowRepair(XDocument document, Dictionary<string, XElement> missing, Dictionary<string, XElement> nodes) =>
		(_document, _missing, _nodes) = (document, missing, nodes);

	internal static DecisionFlowRepair? From(string xml, IReadOnlyList<ValidationDiagnostic> diagnostics, ModelingXmlLimits limits, CancellationToken token)
	{
		if (diagnostics.Count == 0 || diagnostics.Any(d => d.Code != "DEP-GATEWAY-CONDITION"))
		{
			return null;
		}
		var (document, _) = ModelingXmlReader.Read(xml, limits, token);
		var process = document?.Root?.Element(Bpmn + "process");
		if (process is null)
		{
			return null;
		}
		var ids = diagnostics.Select(d => d.ElementId).ToHashSet(StringComparer.Ordinal);
		var missing = process.Elements(Bpmn + "sequenceFlow").Where(f => ids.Contains((string?)f.Attribute("id")))
			.ToDictionary(f => f.Attribute("id")!.Value, StringComparer.Ordinal);
		var nodes = process.Elements().Where(ProcessModelValidator.IsNode).ToDictionary(n => n.Attribute("id")!.Value, StringComparer.Ordinal);
		return missing.Count == ids.Count ? new(document!, missing, nodes) : null;
	}

	internal string Request(string description) => JsonSerializer.Serialize(new
	{
		description,
		exits = _missing.Select(pair => new
		{
			id = pair.Key,
			decision = _nodes[pair.Value.Attribute("sourceRef")!.Value].Attribute("name")?.Value,
			destination = _nodes[pair.Value.Attribute("targetRef")!.Value].Attribute("name")?.Value
		})
	});

	internal string? Apply(string answer, ModelingXmlLimits limits)
	{
		if (answer.Length > limits.MaxBytes)
		{
			return null;
		}
		try
		{
			using var json = JsonDocument.Parse(answer);
			if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("branches", out var rows) ||
				rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != _missing.Count)
			{
				return null;
			}
			var seen = new HashSet<string>(StringComparer.Ordinal);
			foreach (var row in rows.EnumerateArray())
			{
				if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != 3 ||
					row.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetString())))
				{
					return null;
				}
				var id = row[0].GetString()!;
				var condition = row[2].GetString()!;
				if (!seen.Add(id) || !_missing.TryGetValue(id, out var flow) || condition is "true" or "false")
				{
					return null;
				}
				var gateway = _nodes[flow.Attribute("sourceRef")!.Value];
				flow.SetAttributeValue("name", row[1].GetString());
				if (condition == "default")
				{
					if (gateway.Attribute("default") is not null)
					{
						return null;
					}
					gateway.SetAttributeValue("default", id);
				}
				else
				{
					flow.Add(new XElement(Bpmn + "conditionExpression", condition));
				}
			}
			return _document.ToString(SaveOptions.DisableFormatting);
		}
		catch (Exception error) when (error is JsonException or XmlException or ArgumentException)
		{
			return null;
		}
	}
}
