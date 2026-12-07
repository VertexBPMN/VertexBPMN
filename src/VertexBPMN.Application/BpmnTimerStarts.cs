using System.Globalization;
using System.Xml;
using Cronos;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Model.Bpmn;

namespace VertexBPMN.Application;

public static class BpmnTimerStarts
{
	public static IReadOnlyList<TimerStartSubscription> Register(BpmnModel model, DateTime anchorUtc, string? cronTimeZone = null)
	{
		var subscriptions = new List<TimerStartSubscription>();
		foreach (var start in (model.Events ?? []).Where(e => e.Type == "startEvent" && e.SubprocessId is null && (e.ProcessId is null || e.ProcessId == model.ProcessId)))
		{
			foreach (var timer in (start.Definitions ?? []).OfType<TimerEventDefinition>())
			{
				try
				{
					var row = Create(start.Id, timer, anchorUtc, cronTimeZone);
					if (row is not null)
					{
						subscriptions.Add(row);
					}
				}
				catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException or CronFormatException)
				{
					throw new BpmnDeploymentValidationException([new ValidationDiagnostic("VEN-TIMER-START", ValidationSeverity.Error,
						"Invalid timer start schedule. Use an ISO date, positive duration, repeating interval or five-field cron.", start.Id)]);
				}
			}
		}

		return subscriptions;
	}

	public const string CronTimeZoneSetting = "Runtime:TimerStarts:CronTimeZone";

	private static TimerStartSubscription? Create(string eventId, TimerEventDefinition timer, DateTime anchorUtc, string? cronTimeZone)
	{
		var row = new TimerStartSubscription { StartEventId = eventId };
		if (timer.TimeDate is { Length: > 0 } date)
		{
			row.DueUtcTicks = DateTimeOffset.Parse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).UtcTicks;
		}
		else if (timer.TimeDuration is { Length: > 0 } duration)
		{
			row.DueUtcTicks = anchorUtc.Add(PositiveDuration(duration)).Ticks;
		}
		else if (timer.TimeCycle is { Length: > 0 } cycle)
		{
			if (cycle.StartsWith('R', StringComparison.Ordinal))
			{
				var parts = cycle.Split('/');
				if (parts.Length != 2 || parts[0].Length == 0)
				{
					throw new FormatException("Invalid repeating interval.");
				}

				row.Remaining = parts[0].Length == 1 ? null : int.Parse(parts[0].AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture);
				if (row.Remaining == 0) { return null; }
				var period = PositiveDuration(parts[1]);
				row.IntervalTicks = period.Ticks;
				row.DueUtcTicks = anchorUtc.Add(period).Ticks;
			}
			else
			{
				row.Cron = cycle;
				row.CronTimeZone = cronTimeZone;
				var next = NextCron(cycle, anchorUtc, cronTimeZone);
				if (!next.HasValue) { return null; }
				row.DueUtcTicks = next.Value.Ticks;
			}
		}
		else
		{
			// Older models can contain an unconfigured timer marker.
			return null;
		}

		return row;
	}

	private static TimeSpan PositiveDuration(string value)
	{
		var duration = XmlConvert.ToTimeSpan(value);
		return duration > TimeSpan.Zero ? duration : throw new FormatException("Expected a positive duration.");
	}

	public static long? NextDueTicks(TimerStartSubscription subscription)
	{
		if (subscription.Cron is { } cron)
		{
			return NextCron(cron, new DateTime(subscription.DueUtcTicks, DateTimeKind.Utc), subscription.CronTimeZone)?.Ticks;
		}

		return subscription.IntervalTicks.HasValue && subscription.Remaining != 1
			? checked(subscription.DueUtcTicks + subscription.IntervalTicks.Value) : null;
	}

	private static DateTime? NextCron(string expression, DateTime afterUtc, string? zone)
		=> CronExpression.Parse(expression).GetNextOccurrence(afterUtc, zone is null ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(zone));
}
