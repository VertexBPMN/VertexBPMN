using Microsoft.AspNetCore.Mvc;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using Microsoft.AspNetCore.Authorization;

namespace VertexBPMN.Api.Controllers;
/// <summary>
/// Load balancer controller for distributed process execution
/// Olympic-level feature: Enterprise Scalability - Load balancing
/// </summary>
[ApiController]
[Route("api/load-balancer")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public controller required for ASP.NET Core MVC discovery and activation.")]
public class LoadBalancerController : ControllerBase
{
	private readonly ILoadBalancingService _loadBalancer;
	private readonly ILogger<LoadBalancerController> _logger;
	public LoadBalancerController(ILoadBalancingService loadBalancer, ILogger<LoadBalancerController> logger)
	{
		_loadBalancer = loadBalancer;
		_logger = logger;
	}

	/// <summary>
	/// Get current load balancing status
	/// </summary>
	[HttpGet("status")]
	public async Task<IActionResult> GetStatus(CancellationToken cancellationToken)
	{
		var status = await _loadBalancer.GetStatusAsync(cancellationToken);
		return Ok(status);
	}

	/// <summary>
	/// Register a new worker node
	/// </summary>
	[HttpPost("workers")]
	[Authorize(Policy = "AdminOnly")]
	[ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
	public async Task<IActionResult> RegisterWorker([FromBody] WorkerRegistrationRequest request)
	{
		if (string.IsNullOrWhiteSpace(request.WorkerId) || string.IsNullOrWhiteSpace(request.HostName) || request.MaxCapacity <= 0)
		{
			return BadRequest(new { Message = "Worker ID, host and positive capacity are required" });
		}
		await _loadBalancer.RegisterWorkerAsync(request);
		if (_logger.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Information))
		{
			_logger.LogInformation("Registered worker {WorkerId} at {HostName}:{Port}", request.WorkerId, request.HostName, request.Port);
		}
		return Ok(new { Message = "Worker registered successfully", request.WorkerId });
	}

	/// <summary>
	/// Unregister a worker node
	/// </summary>
	[HttpDelete("workers/{workerId}")]
	[Authorize(Policy = "AdminOnly")]
	[ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
	public async Task<IActionResult> UnregisterWorker(string workerId)
	{
		await _loadBalancer.UnregisterWorkerAsync(workerId);
		if (_logger.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Information))
		{
			_logger.LogInformation("Unregistered worker {WorkerId}", workerId);
		}
		return Ok(new { Message = "Worker unregistered successfully" });
	}

	/// <summary>
	/// Update worker heartbeat
	/// </summary>
	[HttpPost("workers/{workerId}/heartbeat")]
	[Authorize(Policy = "AdminOnly")]
	[ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
	public async Task<IActionResult> UpdateHeartbeat(string workerId, [FromBody] WorkerHeartbeatRequest request, CancellationToken cancellationToken)
	{
		if (request.CurrentLoad < 0)
		{
			return BadRequest(new { Message = "Current load must be nonnegative" });
		}
		if (!await _loadBalancer.UpdateWorkerHeartbeatAsync(workerId, request.CurrentLoad, cancellationToken))
		{
			return NotFound(new { Message = "Worker not found" });
		}
		return Ok(new { Message = "Heartbeat updated", Timestamp = DateTime.UtcNow });
	}

	/// <summary>
	/// Get list of all workers
	/// </summary>
	[HttpGet("workers")]
	public async Task<IActionResult> GetWorkers(CancellationToken cancellationToken)
	{
		var workers = await _loadBalancer.GetWorkersAsync(cancellationToken);
		return Ok(workers);
	}

	/// <summary>
	/// Get worker health status
	/// </summary>
	[HttpGet("workers/{workerId}/health")]
	public async Task<IActionResult> GetWorkerHealth(string workerId, CancellationToken cancellationToken)
	{
		var health = await _loadBalancer.GetWorkerHealthAsync(workerId, cancellationToken);
		if (health == null)
		{
			return NotFound(new { Message = "Worker not found" });
		}

		return Ok(health);
	}

	/// <summary>
	/// Rebalance workload across workers
	/// </summary>
	[HttpPost("rebalance")]
	[Authorize(Policy = "AdminOnly")]
	[ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
	public async Task<IActionResult> Rebalance(CancellationToken cancellationToken)
	{
		var result = await _loadBalancer.RebalanceAsync(cancellationToken);
		return Ok(result);
	}

	/// <summary>
	/// Get load balancing configuration
	/// </summary>
	[HttpGet("config")]
	[ProducesResponseType(typeof(LoadBalancingConfig), StatusCodes.Status200OK)]
	public async Task<IActionResult> GetConfig(CancellationToken cancellationToken)
	{
		var config = await _loadBalancer.GetConfigurationAsync(cancellationToken);
		return Ok(config);
	}

	/// <summary>
	/// Update load balancing configuration
	/// </summary>
	[HttpPut("config")]
	[Authorize(Policy = "AdminOnly")]
	[ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
	public async Task<IActionResult> UpdateConfig([FromBody] LoadBalancingConfig config, CancellationToken cancellationToken)
	{
		if (!Enum.IsDefined(config.Strategy) || config.WorkerTimeout <= TimeSpan.Zero || config.WorkerTimeout > DateTime.UtcNow - DateTime.MinValue)
		{
			return BadRequest(new { Message = "Unknown strategy or invalid worker timeout" });
		}
		await _loadBalancer.UpdateConfigurationAsync(config, cancellationToken);
		return Ok(new { Message = "Configuration updated successfully" });
	}
}
