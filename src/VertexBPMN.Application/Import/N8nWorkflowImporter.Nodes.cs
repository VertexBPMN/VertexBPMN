using System.Text.Json;
using System.Xml.Linq;

namespace VertexBPMN.Application.Import;

public sealed partial class N8nWorkflowImporter
{
	private static XElement MapNode(N8nNode node, string id, List<N8nImportReportItem> reports, IReadOnlySet<string> calledKeys)
	{
		XElement Map(string element, N8nImportDisposition disposition, string code, string message) =>
			Mapped(node, id, reports, element, disposition, code, message);
		const N8nImportDisposition review = N8nImportDisposition.NeedsReview;
		const N8nImportDisposition migrated = N8nImportDisposition.Migrated;
		const N8nImportDisposition unsupported = N8nImportDisposition.Unsupported;
		switch (node.Type)
		{
			case "n8n-nodes-base.manualTrigger":
			case "n8n-nodes-base.noOp":
				if (node.Version is not (null or 1) || !N8nConditionTranslator.HasOnly(node.Parameters) || HasCredentials(node.Credentials))
				{
					return Map("serviceTask", review, "N8N_NODE_SETTINGS", "Node execution settings require manual mapping.");
				}
				return node.Type == "n8n-nodes-base.manualTrigger"
					? Map("startEvent", migrated, "N8N_MANUAL_START", "Mapped to a manual start event.")
					: Map("intermediateThrowEvent", migrated, "N8N_NOOP", "Mapped to an intermediate throw event without a definition.");
			case "n8n-nodes-base.scheduleTrigger":
			case "n8n-nodes-base.cron":
			case "n8n-nodes-base.interval":
				var start = Map("startEvent", review, "N8N_SCHEDULE_REVIEW",
					"Configure a recurring trigger before deployment. Original schedule: " + N8nTimeRules.DescribeSchedule(node.Parameters));
				if (N8nTimeRules.ScheduleCycle(node.Type, node.Parameters) is { } cycle)
				{
					start.Add(Timer("timeCycle", cycle));
				}
				return start;
			case "n8n-nodes-base.wait":
				if (N8nTimeRules.WaitDuration(node.Parameters, node.Version) is { } duration && !HasCredentials(node.Credentials))
				{
					var wait = Map("intermediateCatchEvent", migrated, "N8N_WAIT_DURATION", "Mapped the fixed wait to a BPMN timer.");
					wait.Add(Timer("timeDuration", duration));
					return wait;
				}
				return Map("userTask", review, "N8N_WAIT_REVIEW", "Configure the wait duration, date or resume trigger manually.");
			case "n8n-nodes-base.merge":
				var merge = Map("parallelGateway", review, "N8N_MERGE_REVIEW", "A BPMN join synchronizes tokens. Configure the n8n item merging and input semantics manually.");
				merge.SetAttributeValue("gatewayDirection", "Converging");
				return merge;
			case "n8n-nodes-base.set":
				return Map("serviceTask", review, "N8N_SET_FIELDS", "Configure the assignments manually. Fields: " + DescribeFields(node.Parameters));
			case "n8n-nodes-base.executeWorkflow":
				return MapCall(node, id, reports, calledKeys);
			case "n8n-nodes-base.code":
				return Map("serviceTask", unsupported, "N8N_CODE_UNSUPPORTED", "Custom executable code was omitted.");
			case "n8n-nodes-base.splitInBatches":
				return Map("serviceTask", unsupported, "N8N_BATCH_UNSUPPORTED", "Batch iteration and its loop state require manual modeling.");
			case "n8n-nodes-base.errorTrigger":
				return Map("serviceTask", unsupported, "N8N_ERROR_TRIGGER_UNSUPPORTED", "The n8n workflow error trigger has no equivalent import binding.");
			default:
				return Map("serviceTask", unsupported, "N8N_NODE_UNSUPPORTED", "Unsupported n8n node retained as a marked service task.");
		}
	}

	private static XElement MapCall(N8nNode node, string id, List<N8nImportReportItem> reports, IReadOnlySet<string> calledKeys)
	{
		var key = TargetKey(node);
		var found = key is not null && calledKeys.Contains(key);
		var call = found
			? Mapped(node, id, reports, "callActivity", N8nImportDisposition.Migrated, "N8N_CALL_RESOLVED", "Mapped to a verified process key in the selected tenant.")
			: Mapped(node, id, reports, "callActivity", N8nImportDisposition.NeedsReview, "N8N_CALL_UNRESOLVED", "Select an existing process in the same tenant and verify its input mapping.");
		if (found)
		{
			call.SetAttributeValue("calledElement", key);
		}
		else
		{
			call.SetAttributeValue(Vertex + "requiredCalledElement", "select-tenant-process");
		}
		return call;
	}

	private static XElement Mapped(N8nNode node, string id, List<N8nImportReportItem> reports, string element, N8nImportDisposition disposition, string code, string message)
	{
		reports.Add(new(node.Name, node.Type, disposition, message) { Code = code });
		var result = new XElement(Bpmn + element, new XAttribute("id", id), new XAttribute("name", node.Name));
		if (disposition != N8nImportDisposition.Migrated)
		{
			result.SetAttributeValue(Vertex + "n8nType", node.Type);
			result.SetAttributeValue(Vertex + "importStatus", disposition == N8nImportDisposition.Unsupported ? "unsupported" : "needsReview");
		}
		return result;
	}

	private static XElement Timer(string kind, string value) =>
		new(Bpmn + "timerEventDefinition", new XElement(Bpmn + kind, value));

	private static string DescribeFields(JsonElement parameters)
	{
		var fields = new SortedSet<string>(StringComparer.Ordinal);
		void Add(JsonElement group)
		{
			if (group.ValueKind != JsonValueKind.Array)
			{
				return;
			}
			foreach (var item in group.EnumerateArray())
			{
				if (N8nConditionTranslator.Text(item, "name") is { Length: > 0 and <= 256 } name &&
					name.All(c => char.IsLetterOrDigit(c) || c is '_' or '.' or '-' or ' '))
				{
					fields.Add(name);
				}
			}
		}
		if (parameters.ValueKind == JsonValueKind.Object)
		{
			if (parameters.TryGetProperty("assignments", out var assignments) && assignments.ValueKind == JsonValueKind.Object &&
				assignments.TryGetProperty("assignments", out var entries))
			{
				Add(entries);
			}
			if (parameters.TryGetProperty("values", out var legacy) && legacy.ValueKind == JsonValueKind.Object)
			{
				foreach (var group in legacy.EnumerateObject())
				{
					Add(group.Value);
				}
			}
		}
		return fields.Count == 0 ? "(no static names)" : string.Join(", ", fields);
	}

	private static string? TargetKey(N8nNode node)
	{
		var p = node.Parameters;
		if (node.Type != "n8n-nodes-base.executeWorkflow" || node.Version is not (null or 1 or 1.1m or 1.2m) ||
			node.ReviewSettings || HasCredentials(node.Credentials) ||
			!N8nConditionTranslator.HasOnly(p, "source", "workflowId", "mode", "options") ||
			(p.TryGetProperty("source", out _) && N8nConditionTranslator.Text(p, "source") != "database") ||
			(p.TryGetProperty("mode", out _) && N8nConditionTranslator.Text(p, "mode") != "once") ||
			(p.TryGetProperty("options", out var options) && (!N8nConditionTranslator.HasOnly(options, "waitForSubWorkflow") ||
				(options.TryGetProperty("waitForSubWorkflow", out var wait) && wait.ValueKind != JsonValueKind.True))) ||
			!p.TryGetProperty("workflowId", out var locator))
		{
			return null;
		}
		var key = locator.ValueKind == JsonValueKind.String ? locator.GetString() : null;
		if (N8nConditionTranslator.HasOnly(locator, "__rl", "mode", "value", "cachedResultName", "cachedResultUrl") &&
			N8nConditionTranslator.Text(locator, "mode") is "id" or "list")
		{
			key = N8nConditionTranslator.Text(locator, "value");
		}
		return key is { Length: > 0 and <= 256 } && (char.IsAsciiLetter(key[0]) || key[0] == '_') && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.') ? key : null;
	}
}
