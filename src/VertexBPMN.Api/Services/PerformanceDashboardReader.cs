using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Api.Services;

internal sealed class PerformanceDashboardReader(BpmnDbContext db)
{
	private const int DetailLimit = 250;
	private const int DurationSampleLimit = 1000;

	internal async Task<object> ProcessesAsync(DateTime now, CancellationToken ct)
	{
		var from = now.AddHours(-1);
		var instances = db.ProcessInstances.AsNoTracking();
		var completed = instances.Where(p => p.Status == ProcessInstanceStatus.Completed && p.EndedAt >= from && p.EndedAt <= now);
		var durations = await completed.OrderByDescending(p => p.EndedAt).ThenBy(p => p.Id).Take(DurationSampleLimit)
			.Select(p => new { p.StartedAt, Ended = p.EndedAt!.Value }).ToListAsync(ct);
		var count = await completed.LongCountAsync(ct);
		var total = await instances.LongCountAsync(ct);
		var running = await instances.LongCountAsync(p => p.Status == ProcessInstanceStatus.Running, ct);
		var today = await instances.LongCountAsync(p => p.Status == ProcessInstanceStatus.Completed && p.EndedAt >= now.Date && p.EndedAt <= now, ct);
		return new
		{
			TotalProcesses = total, ActiveProcesses = running, CompletedToday = today, WindowStartUtc = from, WindowEndUtc = now,
			ProcessThroughput = count / 60d, DurationSampleCount = durations.Count, DurationSampleLimit,
			AverageExecutionTime = durations.Count == 0 ? (TimeSpan?)null : TimeSpan.FromMilliseconds(durations.Average(p => (p.Ended - p.StartedAt).TotalMilliseconds)),
			// Termination is a valid business outcome. This store has no per-process failure-rate measurement.
			ErrorRate = (double?)null
		};
	}

	internal async Task<object> WorkersAsync(DateTime now, CancellationToken ct)
	{
		var cutoff = now.AddMinutes(-2);
		var workers = db.WorkerRegistrations.AsNoTracking();
		var total = await workers.LongCountAsync(ct);
		var active = await workers.LongCountAsync(w => w.LastHeartbeat >= cutoff, ct);
		var idle = await workers.LongCountAsync(w => w.LastHeartbeat >= cutoff && w.CurrentLoad == 0, ct);
		var detail = await workers.OrderBy(w => w.Id).Take(DetailLimit).Select(w => new
		{
			WorkerId = w.Id, w.LastHeartbeat, Active = w.LastHeartbeat >= cutoff, Load = w.MaxCapacity > 0 ? (double?)w.CurrentLoad / w.MaxCapacity : null,
			Capacity = w.MaxCapacity, w.CurrentLoad, w.ActiveTasks
		}).ToListAsync(ct);
		return new { TotalWorkers = total, ActiveWorkers = active, IdleWorkers = idle, WorkerLoad = detail, HeartbeatCutoffUtc = cutoff, Truncated = total > detail.Count };
	}

	internal async Task<object> QueueAsync(CancellationToken ct)
	{
		var pending = Pending();
		var count = await pending.LongCountAsync(ct);
		var oldest = await pending.MinAsync(token => (DateTime?)token.CreatedAt, ct);
		var byType = await pending.GroupBy(token => token.NodeType).Select(g => new { Type = g.Key, Count = g.LongCount() })
			.OrderByDescending(item => item.Count).ThenBy(item => item.Type).Take(DetailLimit).ToDictionaryAsync(item => item.Type, item => item.Count, StringComparer.Ordinal, ct);
		return new { PendingTokens = count, QueueLength = count, OldestToken = oldest, TokensByType = byType, Truncated = byType.Values.Sum() < count };
	}

	internal async Task<object> BalanceAsync(DateTime now, CancellationToken ct)
	{
		var pending = Pending();
		var count = await pending.LongCountAsync(ct);
		var distribution = await pending.Where(t => t.AssignedWorker != null).GroupBy(t => t.AssignedWorker!)
			.Select(g => new { Worker = g.Key, Count = g.LongCount() }).OrderByDescending(item => item.Count)
			.ThenBy(item => item.Worker).Take(DetailLimit).ToDictionaryAsync(item => item.Worker, item => item.Count, StringComparer.Ordinal, ct);
		var unassigned = await pending.LongCountAsync(t => t.AssignedWorker == null, ct);
		return new
		{
			PendingTokens = count, QueueLength = count, Workers = await WorkersAsync(now, ct), Timestamp = now,
			LoadDistribution = new { Distribution = distribution, Unassigned = unassigned, Truncated = distribution.Values.Sum() + unassigned < count }
		};
	}

	private IQueryable<ExecutionToken> Pending() => db.ExecutionTokens.AsNoTracking()
		.Where(t => t.State == ExecutionToken.PendingState);
}
