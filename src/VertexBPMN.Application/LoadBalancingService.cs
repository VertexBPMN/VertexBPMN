using System.Text.Json;
using VertexBPMN.Application.Configuration;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;

namespace VertexBPMN.Application;

public sealed class LoadBalancingService(IWorkerNodeManager workers, IWorkerAssignmentStore assignments, IDependencyRegistry registry)
    : ILoadBalancingService
{
    private const string ConfigurationKey = "LoadBalancing:Configuration";

    public async Task<object> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var config = await GetConfigurationAsync(cancellationToken);
        var registered = await GetWorkersAsync(cancellationToken);
        var now = DateTime.UtcNow;
        var active = registered.Count(worker => now - worker.LastHeartbeat < config.WorkerTimeout);
        var capacity = registered.Sum(worker => (long)worker.MaxCapacity);
        var load = registered.Sum(worker => (long)worker.CurrentLoad);
        return new
        {
            TotalWorkers = registered.Count, ActiveWorkers = active, TotalCapacity = capacity, TotalLoad = load,
            AverageLoad = registered.Count == 0 ? 0 : Math.Round((double)load / registered.Count, 2),
            LoadPercentage = capacity == 0 ? 0 : Math.Round((double)load / capacity * 100, 1),
            config.Strategy, IsHealthy = active > 0 && active >= config.MinimumWorkers, Timestamp = now
        };
    }

    public Task RegisterWorkerAsync(WorkerRegistrationRequest worker) => workers.RegisterWorkerAsync(worker);

    public Task UnregisterWorkerAsync(string workerId) => workers.UnregisterWorkerAsync(workerId);

    public Task<bool> UpdateWorkerHeartbeatAsync(string workerId, int currentLoad, CancellationToken cancellationToken = default)
        => assignments.UpdateHeartbeatAsync(workerId, currentLoad, cancellationToken);

    public Task<List<WorkerNode>> GetWorkersAsync(CancellationToken cancellationToken = default)
        => assignments.ListWorkersAsync(cancellationToken);

    public async Task<object?> GetWorkerHealthAsync(string workerId, CancellationToken cancellationToken = default)
    {
        var worker = await assignments.FindWorkerAsync(workerId, cancellationToken);
        if (worker is null)
        {
            return null;
        }

        var config = await GetConfigurationAsync(cancellationToken);
        var timeSinceHeartbeat = DateTime.UtcNow - worker.LastHeartbeat;
        var healthy = timeSinceHeartbeat < config.WorkerTimeout;
        return new
        {
            WorkerId = worker.Id, IsHealthy = healthy, worker.LastHeartbeat, TimeSinceHeartbeat = timeSinceHeartbeat,
            worker.CurrentLoad, worker.MaxCapacity, worker.SupportedNodeTypes,
            LoadPercentage = worker.MaxCapacity == 0 ? 0 : Math.Round((double)worker.CurrentLoad / worker.MaxCapacity * 100, 1),
            Status = healthy ? "Online" : "Offline"
        };
    }

    public async Task<object> RebalanceAsync(CancellationToken cancellationToken = default)
    {
        var config = await GetConfigurationAsync(cancellationToken);
        var count = await assignments.RebalanceAsync(config, cancellationToken);
        return new { Message = "Rebalancing completed", RebalancedTokens = count, config.Strategy, Timestamp = DateTime.UtcNow };
    }

    public async Task<LoadBalancingConfig> GetConfigurationAsync(CancellationToken cancellationToken = default)
    {
        var entry = await registry.GetAsync(ConfigurationKey, cancellationToken);
        return entry is null ? new LoadBalancingConfig() : JsonSerializer.Deserialize<LoadBalancingConfig>(entry.Value)
            ?? throw new InvalidOperationException("Invalid persisted load balancing configuration.");
    }

    public Task UpdateConfigurationAsync(LoadBalancingConfig config, CancellationToken cancellationToken = default)
        => registry.SetAsync(ConfigurationKey, JsonSerializer.Serialize(config), cancellationToken);
}
