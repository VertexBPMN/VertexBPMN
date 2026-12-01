using System.Text.Json;
using System.Xml;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Engine.Execution;

public static class InstanceNodeProgress
{
	internal const string VisitedEvent = "NODE_VISITED";
	internal const string CancelledEvent = "NODE_WAIT_CANCELLED";

	public static async Task<IReadOnlyDictionary<string, string>> ReadAsync(BpmnDbContext db, ProcessInstance instance, string xml,
		IReadOnlyList<ExecutionToken> tokens, CancellationToken cancellationToken)
	{
		var ids = ReadNodeIds(xml, instance.ProcessId, cancellationToken);
		if (ids.Count == 0)
		{
			return new Dictionary<string, string>(StringComparer.Ordinal);
		}
		var history = db.HistoryEvents.AsNoTracking().Where(e => e.ProcessInstanceId == instance.Id && e.TenantId == instance.TenantId);
		var start = await history.Where(e => e.EventType == "PROCESS_STARTED").Select(e => e.Data).FirstOrDefaultAsync(cancellationToken);
		var visited = await history.Where(e => e.EventType == VisitedEvent || e.EventType.EndsWith("_COMPLETED") ||
			e.EventType == "TIMER_FIRED" || e.EventType.EndsWith("_CORRELATED") || e.EventType.EndsWith("_CAUGHT") || e.EventType == "EVENT_SUBPROCESS_TRIGGERED")
			.Select(e => e.ElementId).Distinct().ToListAsync(cancellationToken);
		var completed = visited.ToHashSet(StringComparer.Ordinal);
		var completeHistory = HasCompleteHistory(start);
		var interrupted = await history.Where(e => e.EventType == CancelledEvent)
			.Select(e => new { e.ElementId, e.Details }).ToArrayAsync(cancellationToken);
		var interruptedTokens = interrupted.Select(e => e.Details).ToHashSet(StringComparer.Ordinal);
		var successfulWaits = tokens.Where(t => t.State == ExecutionToken.CompletedState && !interruptedTokens.Contains(t.Id.ToString("N")))
			.Select(t => t.CurrentNodeId).ToHashSet(StringComparer.Ordinal);
		if (!completeHistory)
		{
			completed.UnionWith(successfulWaits);
		}
		var active = instance.ActiveTokens.Concat(instance.ActiveTasks).ToHashSet(StringComparer.Ordinal);
		if (instance.Status is ProcessInstanceStatus.Running or ProcessInstanceStatus.Suspended)
		{
			active.UnionWith(tokens.Where(t => t.State == ExecutionToken.FailedState).Select(t => t.CurrentNodeId));
		}
		var unseen = completeHistory ? "Open" : "Unknown";
		var states = ids.ToDictionary(id => id, id => completed.Contains(id) ? "Completed" : unseen, StringComparer.Ordinal);
		// Interrupting a user task closes its execution token as well. The task row records the outcome.
		var tasks = db.Tasks.AsNoTracking().Where(t => t.ProcessInstanceId == instance.Id);
		var cancelled = await tasks.Where(t => t.Status == UserTaskStatus.Cancelled &&
			!tasks.Any(other => other.ActivityId == t.ActivityId && other.Status == UserTaskStatus.Completed))
			.Select(t => t.ActivityId).Distinct().ToListAsync(cancellationToken);
		var cancelledWaits = interrupted.Select(e => e.ElementId).Where(id => completed.Contains(id) && !successfulWaits.Contains(id));
		foreach (var id in cancelled.Concat(cancelledWaits).Where(ids.Contains))
		{
			states[id] = "Cancelled";
		}
		foreach (var id in active.Where(ids.Contains))
		{
			states[id] = "Active";
		}
		return states;
	}

	private static bool HasCompleteHistory(string? start)
	{
		if (start is null)
		{
			return false;
		}
		try
		{
			using var data = JsonDocument.Parse(start);
			return data.RootElement.ValueKind == JsonValueKind.Object && data.RootElement.TryGetProperty("nodeProgressVersion", out var version) &&
				version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var value) && value == 1;
		}
		catch (JsonException) { return false; }
	}

	private static HashSet<string> ReadNodeIds(string xml, string processId, CancellationToken token)
	{
		var ids = new HashSet<string>(StringComparer.Ordinal);
		if (string.IsNullOrWhiteSpace(xml))
		{
			return ids;
		}
		const string bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
		using var input = new StringReader(xml);
		using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
		try
		{
			while (reader.Read())
			{
				token.ThrowIfCancellationRequested();
				if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != bpmn || reader.LocalName != "process" ||
					reader.GetAttribute("id") != processId)
				{
					continue;
				}
				using var process = reader.ReadSubtree();
				while (process.Read())
				{
					token.ThrowIfCancellationRequested();
					if (process.NodeType == XmlNodeType.Element && process.NamespaceURI == bpmn && IsFlowNode(process.LocalName) && process.GetAttribute("id") is { Length: > 0 } id)
					{
						ids.Add(id);
					}
				}
				break;
			}
		}
		catch (XmlException) { ids.Clear(); }
		return ids;
	}

	internal static bool IsFlowNode(string kind) => kind is "startEvent" or "endEvent" or "intermediateCatchEvent" or "intermediateThrowEvent"
		or "boundaryEvent" or "serviceTask" or "userTask" or "scriptTask" or "task" or "manualTask" or "businessRuleTask" or "sendTask"
		or "receiveTask" or "exclusiveGateway" or "inclusiveGateway" or "parallelGateway" or "eventBasedGateway" or "complexGateway"
		or "callActivity" or "subProcess" or "transaction";
}
