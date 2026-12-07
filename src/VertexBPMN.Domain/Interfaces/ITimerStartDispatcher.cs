namespace VertexBPMN.Domain.Interfaces;

public interface ITimerStartDispatcher
{
	Task DispatchDueAsync(CancellationToken cancellationToken);
}
