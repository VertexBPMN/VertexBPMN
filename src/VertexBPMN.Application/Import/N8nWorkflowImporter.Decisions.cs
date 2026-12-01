using System.Text.Json;
using System.Xml.Linq;

namespace VertexBPMN.Application.Import;

public sealed partial class N8nWorkflowImporter
{
	private static void ConfigureDecision(XElement process, N8nNode node, XElement gateway, N8nFlow[] branches,
		Dictionary<string, XElement> flows, List<N8nImportReportItem> reports)
	{
		var id = RequiredElementId(gateway);
		if (IsIfNode(node) && node.Condition is { } predicate && branches.Select(b => b.Branch).SequenceEqual([0, 1]))
		{
			flows[branches[0].Id].Add(new XElement(Bpmn + "conditionExpression", new XCData(predicate)));
			gateway.SetAttributeValue("default", branches[1].Id);
			reports.Add(new(node.Name, node.Type, N8nImportDisposition.Migrated, "Mapped to an exclusive gateway with a translated condition and default branch.") { Code = "N8N_IF_TRANSLATED" });
			return;
		}
		if (node.Type == "n8n-nodes-base.switch" && TryConfigureSwitch(process, node, gateway, branches, flows))
		{
			reports.Add(new(node.Name, node.Type, N8nImportDisposition.Migrated, "Mapped all routing rules in order and configured the fallback.") { Code = "N8N_SWITCH_TRANSLATED" });
			return;
		}

		gateway.Elements(Bpmn + "outgoing").Remove();
		if (branches.Length == 0)
		{
			var reviewId = "review_" + id;
			process.Add(new XElement(Bpmn + "userTask", new XAttribute("id", reviewId), new XAttribute("name", "Review routing: " + node.Name)));
			AddDecisionFlow(process, gateway, "reviewflow_" + id, reviewId);
		}
		else
		{
			var choice = gateway;
			if (branches.Length > 1)
			{
				choice = new XElement(Bpmn + "eventBasedGateway", new XAttribute("id", "review_" + id), new XAttribute("name", "Select branch: " + node.Name));
				process.Add(choice);
				AddDecisionFlow(process, gateway, "reviewflow_" + id, RequiredElementId(choice));
			}
			foreach (var branch in branches)
			{
				var waitId = "reviewwait_" + branch.Id;
				process.Add(new XElement(Bpmn + "intermediateCatchEvent", new XAttribute("id", waitId),
					new XAttribute("name", "Review branch to " + branch.Target),
					new XElement(Bpmn + "messageEventDefinition", new XAttribute("messageRef", "reviewmessage_" + branch.Id))));
				AddDecisionFlow(process, choice, "reviewchoice_" + branch.Id, waitId);
				flows[branch.Id].SetAttributeValue("sourceRef", waitId);
			}
		}
		reports.Add(IsIfNode(node)
			? new(node.Name, node.Type, N8nImportDisposition.NeedsReview, "Mapped to an exclusive gateway, but its condition could not be translated. Configure outgoing BPMN conditions manually.") { Code = "N8N_IF_UNTRANSLATABLE" }
			: new(node.Name, node.Type, N8nImportDisposition.NeedsReview, "Configure the Switch rules and fallback before selecting a branch.") { Code = "N8N_SWITCH_UNTRANSLATABLE" });
	}

	private static bool TryConfigureSwitch(XElement process, N8nNode node, XElement gateway, N8nFlow[] branches, Dictionary<string, XElement> flows)
	{
		var parameters = node.Parameters;
		if (node.Version is not (null or 3 or 3.1m or 3.2m) ||
			!N8nConditionTranslator.HasOnly(parameters, "mode", "rules", "options", "looseTypeValidation") ||
			(parameters.TryGetProperty("mode", out _) && N8nConditionTranslator.Text(parameters, "mode") != "rules") ||
			(parameters.TryGetProperty("looseTypeValidation", out var loose) && loose.ValueKind != JsonValueKind.False) ||
			!parameters.TryGetProperty("rules", out var rules) || !N8nConditionTranslator.HasOnly(rules, "values") ||
			!rules.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array ||
			values.GetArrayLength() is 0 or > 100)
		{
			return false;
		}
		var predicates = new List<string>();
		foreach (var rule in values.EnumerateArray())
		{
			if (!N8nConditionTranslator.HasOnly(rule, "conditions", "renameOutput", "outputKey") ||
				!rule.TryGetProperty("conditions", out var filter) || N8nConditionTranslator.ModernFilter(filter) is not { } expression)
			{
				return false;
			}
			predicates.Add(expression);
		}
		var fallback = -1;
		if (parameters.TryGetProperty("options", out var options))
		{
			if (!N8nConditionTranslator.HasOnly(options, "ignoreCase", "looseTypeValidation", "allMatchingOutputs", "fallbackOutput", "renameFallbackOutput") ||
				options.EnumerateObject().Any(p => p.Name is "ignoreCase" or "looseTypeValidation" or "allMatchingOutputs" && p.Value.ValueKind != JsonValueKind.False))
			{
				return false;
			}
			if (options.TryGetProperty("fallbackOutput", out var output))
			{
				if (output.ValueKind == JsonValueKind.Number && output.TryGetInt32(out var index) && index >= 0 && index < predicates.Count)
				{
					fallback = index;
				}
				else if (output.ValueKind == JsonValueKind.String && output.GetString() == "extra")
				{
					fallback = predicates.Count;
				}
				else if (output.ValueKind != JsonValueKind.String || output.GetString() != "none")
				{
					return false;
				}
			}
		}

		if (branches.Any(b => b.Branch >= predicates.Count && b.Branch != fallback) ||
			branches.GroupBy(b => b.Branch).Any(g => g.Count() != 1))
		{
			return false;
		}

		ApplySwitch(process, gateway, branches, flows, predicates, fallback);
		return true;
	}

	private static void ApplySwitch(XElement process, XElement gateway, N8nFlow[] branches,
		Dictionary<string, XElement> flows, List<string> predicates, int fallback)
	{
		var original = branches.ToDictionary(b => b.Branch, b => flows[b.Id]);
		var id = RequiredElementId(gateway);
		var endId = "switchend_" + id;
		XElement DefaultEnd()
		{
			var end = process.Elements(Bpmn + "endEvent").FirstOrDefault(e => (string?)e.Attribute("id") == endId);
			if (end is not null)
			{
				return end;
			}
			end = new XElement(Bpmn + "endEvent", new XAttribute("id", endId), new XAttribute("name", "End " + (string?)gateway.Attribute("name")));
			process.Add(end);
			return end;
		}

		for (var i = 0; i < predicates.Count; i++)
		{
			var flow = original.GetValueOrDefault(i) ??
				AddDecisionFlow(process, gateway, $"switchrule_{i}_{id}", RequiredElementId(DefaultEnd()));
			flow.Add(new XElement(Bpmn + "conditionExpression", new XCData(predicates[i])));
			flow.Remove();
			process.Add(flow);
		}

		var fallbackFlow = original.GetValueOrDefault(fallback);
		if (fallbackFlow is null || fallback < predicates.Count)
		{
			var target = (string?)fallbackFlow?.Attribute("targetRef") ?? RequiredElementId(DefaultEnd());
			fallbackFlow = AddDecisionFlow(process, gateway, "switchfallback_" + id, target);
		}
		gateway.SetAttributeValue("default", RequiredElementId(fallbackFlow));
	}

	private static XElement AddDecisionFlow(XElement process, XElement gateway, string id, string target)
	{
		gateway.Add(new XElement(Bpmn + "outgoing", id));
		var flow = new XElement(Bpmn + "sequenceFlow", new XAttribute("id", id),
			new XAttribute("sourceRef", RequiredElementId(gateway)), new XAttribute("targetRef", target));
		process.Add(flow);
		return flow;
	}
}
