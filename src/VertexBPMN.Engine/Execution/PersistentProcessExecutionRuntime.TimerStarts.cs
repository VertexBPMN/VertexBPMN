using Microsoft.EntityFrameworkCore;
using VertexBPMN.Application;

namespace VertexBPMN.Engine.Execution;

public sealed partial class PersistentProcessExecutionRuntime
{
	internal async Task FireStartTimerAsync(Guid definitionId, string startEventId, long dueTicks, DateTime now, CancellationToken cancellationToken)
	{
		await using var transaction = await BeginTransactionAsync(cancellationToken);
		var timer = await _db.TimerStartSubscriptions.SingleOrDefaultAsync(t => t.DefinitionId == definitionId
			&& t.StartEventId == startEventId && t.DueUtcTicks == dueTicks, cancellationToken);
		if (timer is null) { return; }
		var definition = await _db.ProcessDefinitions.SingleAsync(d => d.Id == definitionId, cancellationToken);
		if (startEventId.Length == 0)
		{
			// Migrations seed existing deployments with a single discovery row. Start their schedules at upgrade.
			var model = await new Parsing.BpmnParser().ParseAsync(definition.BpmnXml, cancellationToken);
			_db.TimerStartSubscriptions.Remove(timer);
			var schedules = BpmnTimerStarts.Register(model, now, _configuration?[BpmnTimerStarts.CronTimeZoneSetting]);
			foreach (var entry in schedules.Where(s => s.DueUtcTicks >= now.Ticks))
			{
				entry.DefinitionId = definitionId;
				_db.TimerStartSubscriptions.Add(entry);
			}
		}
		else
		{
			var next = BpmnTimerStarts.NextDueTicks(timer);
			if (next.HasValue)
			{
				timer.DueUtcTicks = next.Value;
				timer.Remaining--;
			}
			else
			{
				_db.TimerStartSubscriptions.Remove(timer);
			}

			// Claim before running any task. A losing worker rolls back without visiting the start node.
			await _db.SaveChangesAsync(cancellationToken);
			await CreateAndStartFromStartEventAsync(definition, startEventId, null, definition.TenantId, cancellationToken,
				new DateTime(dueTicks, DateTimeKind.Utc));
		}

		await _db.SaveChangesAsync(cancellationToken);
		if (transaction is not null) { await transaction.CommitAsync(cancellationToken); }
	}
}
