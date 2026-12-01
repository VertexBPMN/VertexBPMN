using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;

namespace VertexBPMN.Engine.Execution;

public sealed partial class PersistentProcessExecutionRuntime
{
	private Task<List<ExecutionToken>> WaitingActivityTokensAsync(Guid instanceId, string activityId, CancellationToken token) =>
		_db.ExecutionTokens.Where(t => t.ProcessInstanceId == instanceId && t.CurrentNodeId == activityId && t.State == ExecutionToken.WaitingState).ToListAsync(token);

	private async Task CancelActivityTokensAsync(Guid instanceId, string activityId, CancellationToken token) =>
		await CancelTokensAsync(instanceId, await WaitingActivityTokensAsync(instanceId, activityId, token), token);

	private async Task CancelTokensAsync(Guid instanceId, IEnumerable<ExecutionToken> waits, CancellationToken cancellationToken)
	{
		ProcessInstance? instance = null;
		foreach (var wait in waits.Where(t => t.State == ExecutionToken.WaitingState))
		{
			instance ??= await _db.ProcessInstances.FindAsync([instanceId], cancellationToken)
				?? throw new InvalidOperationException("Prozessinstanz der wartenden Ausführung fehlt.");
			wait.State = ExecutionToken.CompletedState;
			wait.Revision++;
			AddHistory(instance, InstanceNodeProgress.CancelledEvent, wait.CurrentNodeId, null, wait.Id.ToString("N"));
		}
	}

	private async Task RecordVisitedNodesAsync(ProcessInstance instance, HashSet<string> visited, CancellationToken token)
	{
		// Nested advancement can stage markers before the containing transaction is saved.
		visited.ExceptWith(_db.HistoryEvents.Local.Where(e => e.ProcessInstanceId == instance.Id && e.EventType == InstanceNodeProgress.VisitedEvent)
			.Select(e => e.ElementId));
		if (visited.Count == 0)
		{
			return;
		}
		if (_db.Entry(instance).State != EntityState.Added)
		{
			var recorded = await _db.HistoryEvents.AsNoTracking().Where(e => e.ProcessInstanceId == instance.Id &&
				e.EventType == InstanceNodeProgress.VisitedEvent && visited.Contains(e.ElementId)).Select(e => e.ElementId).ToArrayAsync(token);
			visited.ExceptWith(recorded);
		}
		foreach (var id in visited)
		{
			AddHistory(instance, InstanceNodeProgress.VisitedEvent, id, null);
		}
	}
}
