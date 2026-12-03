using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Api.AiModels;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Required constructor dependency of the public MVC controller.")]
public sealed class AiModelMutation(BpmnDbContext database, AiModelAuditDelivery audit)
{
	internal async Task<T> CommitAsync<T>(string tenant, string subject, Func<Task<T>> change,
		Func<T, (string Action, string ResourceId)> describe, CancellationToken token)
	{
		Guid eventId;
		T result;
		await using (var transaction = await database.Database.BeginTransactionAsync(token))
		{
			result = await change();
			var (action, resourceId) = describe(result);
			eventId = audit.Stage(database, tenant, subject, action, resourceId);
			await database.SaveChangesAsync(token);
			await transaction.CommitAsync(token);
		}
		await audit.DeliverAsync(eventId, token);
		return result;
	}
}
