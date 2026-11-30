using System.Data.Common;
using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using VertexBPMN.Api.Services;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Api.Controllers;

/// <summary>Process-wide and cluster-wide operational measurements for administrators.</summary>
[ApiController]
[Authorize(Policy = "AdminOnly")]
[Route("api/performance")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public controller required for ASP.NET Core MVC discovery and activation.")]
public sealed class PerformanceController(BpmnDbContext db, PerformanceSampler samples, TimeProvider clock, HealthCheckService health) : ControllerBase
{
	private readonly PerformanceDashboardReader _reader = new(db);

	[HttpGet("metrics")]
	[ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
	public IActionResult GetMetrics() => Ok(SystemMetrics());

	[HttpGet("dashboard")]
	public Task<IActionResult> GetDashboard(CancellationToken cancellationToken)
	{
		var now = clock.GetUtcNow().UtcDateTime;
		return FromStoreAsync(async () => new
		{
			SystemMetrics = SystemMetrics(), ProcessMetrics = await _reader.ProcessesAsync(now, cancellationToken),
			WorkerMetrics = await _reader.WorkersAsync(now, cancellationToken), QueueMetrics = await _reader.QueueAsync(cancellationToken),
			Timestamp = now
		});
	}

	[HttpGet("trends")]
	[ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
	public IActionResult GetTrends([FromQuery] int hours = 24) => hours is >= 1 and <= 24
		? Ok(samples.Read(hours)) : BadRequest(new { error = "hours must be between 1 and 24." });

	[HttpGet("load-balancer")]
	public Task<IActionResult> GetLoadBalancerStatus(CancellationToken cancellationToken) =>
		FromStoreAsync(() => _reader.BalanceAsync(clock.GetUtcNow().UtcDateTime, cancellationToken));

	[HttpPost("health-check")]
	public async Task<IActionResult> HealthCheck(CancellationToken cancellationToken)
	{
		var report = await health.CheckHealthAsync(check => check.Tags.Contains("ready"), cancellationToken);
		var response = new
		{
			Status = report.Status.ToString(),
			Checks = report.Entries.ToDictionary(pair => pair.Key, pair => pair.Value.Status.ToString(), StringComparer.Ordinal),
			report.TotalDuration, Timestamp = clock.GetUtcNow()
		};
		return StatusCode(report.Status == HealthStatus.Unhealthy ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status200OK, response);
	}

	[HttpPost("start-monitoring")]
	[ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
	public IActionResult StartMonitoring() => Ok(samples.SetRunning(true));

	[HttpPost("stop-monitoring")]
	[ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
	public IActionResult StopMonitoring() => Ok(samples.SetRunning(false));

	private object SystemMetrics()
	{
		using var process = Process.GetCurrentProcess();
		return new
		{
			CpuUsage = samples.RecentCpu(), CpuIntervalSeconds = PerformanceSampler.Interval.TotalSeconds, Monitoring = samples.ActiveGeneration != 0,
			MemoryUsage = new { WorkingSet = process.WorkingSet64, PrivateMemory = process.PrivateMemorySize64, GcMemory = GC.GetTotalMemory(false),
				WorkingSetMB = process.WorkingSet64 / 1024 / 1024, PrivateMemoryMB = process.PrivateMemorySize64 / 1024 / 1024 },
			ThreadCount = process.Threads.Count, process.HandleCount, Uptime = clock.GetUtcNow().UtcDateTime - process.StartTime.ToUniversalTime(),
			Timestamp = clock.GetUtcNow()
		};
	}

	private async Task<IActionResult> FromStoreAsync(Func<Task<object>> read)
	{
		try
		{
			return Ok(await read());
		}
		catch (Exception ex) when (ex is DbException or TimeoutException or RetryLimitExceededException)
		{
			return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Runtime metrics are unavailable.");
		}
	}
}
