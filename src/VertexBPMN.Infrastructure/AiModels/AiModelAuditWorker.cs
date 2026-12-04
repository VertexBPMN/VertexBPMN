using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace VertexBPMN.Infrastructure.AiModels;

public sealed partial class AiModelAuditWorker(AiModelAuditDelivery delivery, ILogger<AiModelAuditWorker> logger) : BackgroundService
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
			catch (Exception exception) when (exception is not OperationCanceledException)
			{
				LogRetry(logger);
			}
		} while (await timer.WaitForNextTickAsync(stoppingToken));
	}

	[LoggerMessage(4014, LogLevel.Warning, "Registry audit outbox could not be read. Delivery will retry.")]
	private static partial void LogRetry(ILogger logger);
}
