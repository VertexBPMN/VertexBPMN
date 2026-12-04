using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Engine.Modeling;

internal sealed class RegistryModelingLlmClient(
	OllamaModelingClient fallback, ModelingLlmScope scope, IServiceScopeFactory scopes, TimeProvider clock) : IModelingLlmClient
{
	public string ModelVersion => scope.Current?.ModelVersion ?? fallback.ModelVersion;

	public Task<string> CompleteAsync(string systemInstructions, string userData, CancellationToken cancellationToken) =>
		InvokeAsync(client => client.CompleteAsync(systemInstructions, userData, cancellationToken), cancellationToken);

	public Task<string> CompleteJsonAsync(string systemInstructions, string userData, CancellationToken cancellationToken) =>
		InvokeAsync(client => client.CompleteJsonAsync(systemInstructions, userData, cancellationToken), cancellationToken);

	private async Task<string> InvokeAsync(Func<IModelingLlmClient, Task<string>> complete, CancellationToken token)
	{
		if (scope.Current is not { } operation)
		{
			return await complete(fallback);
		}

		await using var invocation = scopes.CreateAsyncScope();
		var services = invocation.ServiceProvider;
		var db = services.GetRequiredService<BpmnDbContext>();
		try
		{
			var enabled = await db.FeatureFlags.AsNoTracking().AnyAsync(flag => flag.Name == "ai-models" && flag.Enabled, token);
			var connection = enabled
				? await services.GetRequiredService<AiModelUsagePolicy>().ResolveAsync(operation.TenantId, operation.FeatureKey, token)
				: null;
			operation.Select(connection, fallback.ModelVersion);
			if (connection is null)
			{
				return await complete(fallback);
			}

			var client = services.GetRequiredService<AiModelProviderFactory>().Create(connection);
			var result = await complete(client);
			var now = clock.GetUtcNow().UtcDateTime;
			await new AiModelQueries(db, operation.TenantId).Connections
				.Where(row => row.Id == connection.Id && row.Version == connection.Version && (row.LastUsedAt == null || row.LastUsedAt < now))
				.ExecuteUpdateAsync(update => update.SetProperty(row => row.LastUsedAt, now), token);
			return result;
		}
		catch (AiModelProviderException exception) when (exception.Failure == AiModelProviderFailure.Timeout)
		{
			throw new OperationCanceledException("Das Modell hat das Zeitlimit überschritten.", exception, token);
		}
		catch (Exception exception) when (exception is AiModelUsageException or AiModelProviderException or AiModelEndpointException)
		{
			throw new ModelingProviderException();
		}
	}
}
