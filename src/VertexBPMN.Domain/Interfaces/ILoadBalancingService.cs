using VertexBPMN.Domain.Entities;

namespace VertexBPMN.Domain.Interfaces;

public interface ILoadBalancingService
{
    Task<object> GetStatusAsync(CancellationToken cancellationToken = default);
    Task RegisterWorkerAsync(WorkerRegistrationRequest worker);
    Task UnregisterWorkerAsync(string workerId);
    Task<bool> UpdateWorkerHeartbeatAsync(string workerId, int currentLoad, CancellationToken cancellationToken = default);
    Task<List<WorkerNode>> GetWorkersAsync(CancellationToken cancellationToken = default);
    Task<object?> GetWorkerHealthAsync(string workerId, CancellationToken cancellationToken = default);
    Task<object> RebalanceAsync(CancellationToken cancellationToken = default);
    Task<LoadBalancingConfig> GetConfigurationAsync(CancellationToken cancellationToken = default);
    Task UpdateConfigurationAsync(LoadBalancingConfig config, CancellationToken cancellationToken = default);
}
