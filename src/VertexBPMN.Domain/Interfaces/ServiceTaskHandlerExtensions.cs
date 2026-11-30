namespace VertexBPMN.Domain.Interfaces;

public static class ServiceTaskHandlerExtensions
{
    public static Task ExecuteForTenantAsync(this IServiceTaskHandler handler, string? tenantId, IDictionary<string, string> attributes,
        IDictionary<string, object> variables, CancellationToken cancellationToken)
        => handler is ITenantServiceTaskHandler scoped
            ? scoped.ExecuteAsync(tenantId, attributes, variables, cancellationToken)
            : handler.ExecuteAsync(attributes, variables, cancellationToken);
}
