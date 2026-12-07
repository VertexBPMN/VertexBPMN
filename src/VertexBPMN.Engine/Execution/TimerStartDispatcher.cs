using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Engine.Execution;

internal sealed class TimerStartDispatcher(BpmnDbContext db, IServiceScopeFactory scopes, TimeProvider clock, ILogger<TimerStartDispatcher> logger) : ITimerStartDispatcher
{
	public async Task DispatchDueAsync(CancellationToken cancellationToken)
	{
		var now = clock.GetUtcNow().UtcDateTime;
		var due = await db.TimerStartSubscriptions.AsNoTracking().Where(t => t.DueUtcTicks <= now.Ticks)
			.OrderBy(t => t.DueUtcTicks).Select(t => new { t.DefinitionId, t.StartEventId, t.DueUtcTicks }).ToListAsync(cancellationToken);
		foreach (var timer in due)
		{
			await using var scope = scopes.CreateAsyncScope();
			var runtime = scope.ServiceProvider.GetRequiredService<PersistentProcessExecutionRuntime>();
			try
			{
				await runtime.FireStartTimerAsync(timer.DefinitionId, timer.StartEventId, timer.DueUtcTicks, now, cancellationToken);
			}
			catch (DbUpdateConcurrencyException)
			{
				// Another executor advanced the schedule, or a redeployment retired it.
			}
			catch (Exception error) when (!cancellationToken.IsCancellationRequested)
			{
				logger.LogError(error, "Could not dispatch timer start {StartEventId} of definition {DefinitionId}", timer.StartEventId, timer.DefinitionId);
			}
		}
	}
}
