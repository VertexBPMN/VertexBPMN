namespace VertexBPMN.Domain.Entities;

public sealed class TimerStartSubscription
{
	public Guid DefinitionId { get; set; }
	public string StartEventId { get; set; } = string.Empty;
	public long DueUtcTicks { get; set; }
	public string? Cron { get; set; }
	public string? CronTimeZone { get; set; }
	public long? IntervalTicks { get; set; }
	public int? Remaining { get; set; }
}
