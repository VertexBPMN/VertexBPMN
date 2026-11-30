using VertexBPMN.Domain.Entities;

namespace VertexBPMN.Domain.Interfaces;

public interface IDistributedTokenExecutionStore
{
    Task DistributeAsync(ExecutionToken token, Func<ExecutionToken, CancellationToken, Task> publish, CancellationToken cancellationToken);
    Task<bool> TryExecuteTokenAsync(ExecutionToken token, Func<CancellationToken, Task> execute, CancellationToken cancellationToken);
}
