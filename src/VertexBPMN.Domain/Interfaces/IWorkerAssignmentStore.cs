using VertexBPMN.Domain.Entities;

namespace VertexBPMN.Domain.Interfaces;

public interface IWorkerAssignmentStore
{
    Task<List<WorkerNode>> ListWorkersAsync(CancellationToken cancellationToken);
    Task<WorkerNode?> FindWorkerAsync(string id, CancellationToken cancellationToken);
    Task<bool> UpdateHeartbeatAsync(string id, int currentLoad, CancellationToken cancellationToken);
    Task<int> RebalanceAsync(LoadBalancingConfig configuration, CancellationToken cancellationToken);
}
