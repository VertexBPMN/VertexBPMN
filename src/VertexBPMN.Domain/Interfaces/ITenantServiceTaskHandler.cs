namespace VertexBPMN.Domain.Interfaces;

public interface ITenantServiceTaskHandler : IServiceTaskHandler
{
    Task ExecuteAsync(string? tenantId, IDictionary<string, string> attributes, IDictionary<string, object> variables, CancellationToken cancellationToken);
}
