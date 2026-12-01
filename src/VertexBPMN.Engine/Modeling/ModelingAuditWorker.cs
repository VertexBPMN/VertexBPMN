using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace VertexBPMN.Engine.Modeling;

public sealed partial class ModelingAuditWorker(DraftAuditDelivery delivery, ILogger<ModelingAuditWorker> logger) : BackgroundService
{
	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
		do
		{
			try
			{
				await delivery.DrainAsync(stoppingToken);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				LogRetry(logger);
			}
		} while (await timer.WaitForNextTickAsync(stoppingToken));
	}

	[LoggerMessage(4012, LogLevel.Warning, "Modeling audit outbox could not be read. Delivery will retry.")]
	private static partial void LogRetry(ILogger logger);
}
