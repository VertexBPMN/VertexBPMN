using System.Xml;
using System.Xml.Linq;
using VertexBPMN.Domain.Model.Bpmn;

namespace VertexBPMN.Engine.Modeling;

public sealed class ProcessModelEditor(ModelingXmlLimits limits)
{
	private static readonly XNamespace Bpmn = ModelingXmlReader.Bpmn;

	public (ModelingXmlResult Result, ModelElementDiff Diff) Preview(string xml, IReadOnlyList<ModelOperation?> operations,
		CancellationToken cancellationToken)
	{
		var (original, parseError) = ModelingXmlReader.Read(xml, limits, cancellationToken);
		if (parseError is { } error)
		{
			return Unchanged(xml, error);
		}
		var document = new XDocument(original!);
		var groups = document.Descendants().Attributes("id").ToLookup(a => a.Value, a => a.Parent!, StringComparer.Ordinal);
		var duplicate = groups.FirstOrDefault(g => g.Skip(1).Any());
		if (duplicate is not null)
		{
			return Unchanged(xml, Issue("MODEL-ID-DUPLICATE", duplicate.Key));
		}
		var index = groups.ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
		if (operations.Count > limits.MaxElements)
		{
			return Unchanged(xml, Issue("EDIT-LIMIT", null));
		}
		long textLength = 0;
		foreach (var operation in operations)
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (operation is null)
			{
				return Unchanged(xml, Issue("EDIT-TYPE", null));
			}
			var text = operation switch
			{
				ModelOperation.AddTask task => task.Name,
				ModelOperation.UpdateCondition change => change.Expression,
				_ => null
			};
			textLength += (long)(operation.ElementId?.Length ?? 0) + (text?.Length ?? 0);
			if (textLength > limits.MaxBytes)
			{
				return Unchanged(xml, Issue("EDIT-LIMIT", null));
			}
			var failure = Apply(operation, text, index);
			if (failure is { } invalid)
			{
				return Unchanged(xml, invalid);
			}
		}
		var diff = ModelElementDiff.Compare(original!, document);
		if (diff.Added.Count == 0 && diff.Changed.Count == 0 && diff.Removed.Count == 0)
		{
			return (new(xml, []), diff);
		}
		var updated = document.ToString(SaveOptions.DisableFormatting);
		var (_, sizeError) = ModelingXmlReader.Read(updated, limits, cancellationToken);
		return sizeError is { } limitError ? Unchanged(xml, limitError) : (new(updated, []), diff);
	}

	private static ValidationDiagnostic? Apply(ModelOperation operation, string? text, Dictionary<string, XElement> index)
	{
		if (string.IsNullOrWhiteSpace(operation.ElementId))
		{
			return Issue("EDIT-ID", null);
		}
		try
		{
			XmlConvert.VerifyNCName(operation.ElementId);
			XmlConvert.VerifyXmlChars(text ?? string.Empty);
		}
		catch (XmlException)
		{
			return Issue("EDIT-ID", null);
		}
		if (operation is ModelOperation.UpdateCondition change)
		{
			return UpdateCondition(change, index);
		}
		if (index.ContainsKey(operation.ElementId))
		{
			return Issue("MODEL-ID-DUPLICATE", operation.ElementId);
		}
		return operation switch
		{
			ModelOperation.AddTask task when task.TaskType is "userTask" or "serviceTask" =>
				AddNode(task.ElementId, task.ProcessId, task.TaskType, task.Name, index),
			ModelOperation.CreateGateway gateway when gateway.GatewayType is "exclusiveGateway" or "parallelGateway" =>
				AddNode(gateway.ElementId, gateway.ProcessId, gateway.GatewayType, null, index),
			ModelOperation.ConnectElements flow => Connect(flow, index),
			_ => Issue("EDIT-TYPE", operation.ElementId)
		};
	}

	private static ValidationDiagnostic? AddNode(string id, string scopeId, string type, string? name, Dictionary<string, XElement> index)
	{
		if (string.IsNullOrWhiteSpace(scopeId) || !index.TryGetValue(scopeId, out var scope) || (scope.Name != Bpmn + "process" && scope.Name != Bpmn + "subProcess"))
		{
			return Issue("EDIT-SCOPE", scopeId);
		}
		var node = new XElement(Bpmn + type, new XAttribute("id", id));
		node.SetAttributeValue("name", name);
		scope.Add(node);
		index.Add(id, node);
		return null;
	}

	private static ValidationDiagnostic? Connect(ModelOperation.ConnectElements flow, Dictionary<string, XElement> index)
	{
		if (string.IsNullOrWhiteSpace(flow.SourceId) || string.IsNullOrWhiteSpace(flow.TargetId) ||
			!index.TryGetValue(flow.SourceId, out var source) || !ProcessModelValidator.IsNode(source) ||
			!index.TryGetValue(flow.TargetId, out var target) || !ProcessModelValidator.IsNode(target) || source.Parent is null || source.Parent != target.Parent)
		{
			return Issue("DEP-FLOW-ENDPOINT", flow.ElementId);
		}
		if (source.Name == Bpmn + "endEvent" || target.Name == Bpmn + "startEvent")
		{
			return Issue("MODEL-EVENT-DIRECTION", flow.ElementId);
		}
		var edge = new XElement(Bpmn + "sequenceFlow", new XAttribute("id", flow.ElementId),
			new XAttribute("sourceRef", flow.SourceId), new XAttribute("targetRef", flow.TargetId));
		source.Parent.Add(edge);
		index.Add(flow.ElementId, edge);
		if (source.Elements(Bpmn + "outgoing").Any())
		{
			source.Elements(Bpmn + "outgoing").Last().AddAfterSelf(new XElement(Bpmn + "outgoing", flow.ElementId));
		}
		if (target.Elements(Bpmn + "incoming").Any())
		{
			target.Elements(Bpmn + "incoming").Last().AddAfterSelf(new XElement(Bpmn + "incoming", flow.ElementId));
		}
		return null;
	}

	private static ValidationDiagnostic? UpdateCondition(ModelOperation.UpdateCondition change, Dictionary<string, XElement> index)
	{
		if (!index.TryGetValue(change.ElementId, out var flow) || flow.Name != Bpmn + "sequenceFlow" || string.IsNullOrWhiteSpace(change.Expression))
		{
			return Issue("EDIT-CONDITION", change.ElementId);
		}
		var expressions = flow.Elements(Bpmn + "conditionExpression").Take(2).ToArray();
		if (expressions.Length > 1 || expressions.Any(e => e.HasElements))
		{
			return Issue("EDIT-CONDITION", change.ElementId);
		}
		if (expressions.Length == 0)
		{
			flow.Add(new XElement(Bpmn + "conditionExpression", change.Expression));
		}
		else
		{
			expressions[0].Value = change.Expression;
		}
		return null;
	}

	private static ValidationDiagnostic Issue(string code, string? id) =>
		new(code, ValidationSeverity.Error, "Element-ID, Typ und Prozessbereich der Operation prüfen.", id, "Edit");

	private static (ModelingXmlResult, ModelElementDiff) Unchanged(string xml, ValidationDiagnostic error) =>
		(new(xml, [error]), new([], [], []));
}
