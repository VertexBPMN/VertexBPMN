using System.Diagnostics;

namespace VertexBPMN.Api.Services;

internal sealed class PerformanceMeasurementMiddleware(RequestDelegate next, PerformanceSampler sampler)
{
	public async Task InvokeAsync(HttpContext context)
	{
		var generation = sampler.ActiveGeneration;
		if (generation == 0)
		{
			await next(context);
			return;
		}
		var started = Stopwatch.GetTimestamp();
		try
		{
			await next(context);
		}
		finally
		{
			sampler.RecordRequest(generation, Stopwatch.GetElapsedTime(started));
		}
	}
}
