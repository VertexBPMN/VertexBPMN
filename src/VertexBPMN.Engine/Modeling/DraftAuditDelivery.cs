using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Infrastructure.Persistence.Services;

namespace VertexBPMN.Engine.Modeling;

public sealed partial class DraftAuditDelivery(IServiceScopeFactory scopes, ILogger<DraftAuditDelivery> logger)
{
	internal static ModelingAuditRecord Enqueue(BpmnDbContext database, ProcessModelDraft draft, ModelingIdentity actor, string action, TimeProvider clock)
	{
		var details = JsonSerializer.Serialize(new
		{
			draft.PromptVersion,
			draft.ModelVersion,
			draft.PromptHash,
			draft.PromptLength,
			draft.Revision,
			Status = draft.Xml is null && draft.State == ProcessModelDraftState.Draft ? "Invalid" : draft.State.ToString()
		});
		return database.ModelingAuditRecords.Add(new ModelingAuditRecord
		{
			Id = Guid.NewGuid(),
			DraftId = draft.Id,
			UserId = actor.Subject,
			TenantId = actor.TenantId,
			Action = action,
			Revision = draft.Revision,
			DetailsJson = details,
			TimestampUtcTicks = clock.GetUtcNow().UtcTicks
		}).Entity;
	}

	internal async Task DeliverAsync(Guid id, CancellationToken token)
	{
		try
		{
			await using var scope = scopes.CreateAsyncScope();
			var source = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
			var record = await source.ModelingAuditRecords.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, token);
			if (record is null)
			{
				return;
			}
			var central = scope.ServiceProvider.GetRequiredService<ProcessMiningEventDbContext>();
			var audit = scope.ServiceProvider.GetRequiredService<IAuditLogService>();
			var correlationId = $"modeling-{record.Id:N}";
			// A crash after the central commit leaves the outbox row for a retry.
			await using (var transaction = await central.Database.BeginTransactionAsync(IsolationLevel.Serializable, token))
			{
				if (!await central.AuditLogs.AsNoTracking().AnyAsync(a => a.Resource == "ProcessModelDraft" && a.CorrelationId == correlationId, token))
				{
					await audit.RecordAsync(new AuditLog
					{
						UserId = record.UserId,
						TenantId = record.TenantId,
						Action = record.Action,
						Resource = "ProcessModelDraft",
						ResourceId = record.DraftId.ToString("D"),
						CorrelationId = correlationId,
						DetailsJson = record.DetailsJson,
						StatusCode = 200,
						Timestamp = new DateTimeOffset(record.TimestampUtcTicks, TimeSpan.Zero)
					}, token);
				}
				await transaction.CommitAsync(token);
			}
			await source.ModelingAuditRecords.Where(r => r.Id == id).ExecuteDeleteAsync(token);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			LogPending(logger, id);
		}
	}

	internal async Task DrainAsync(CancellationToken token)
	{
		await using var scope = scopes.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
		if (!await db.FeatureFlags.AnyAsync(f => f.Name == "ai-modeling", token))
		{
			return;
		}
		var pending = await db.ModelingAuditRecords.AsNoTracking().OrderBy(r => r.TimestampUtcTicks).Select(r => r.Id).Take(32).ToArrayAsync(token);
		foreach (var id in pending)
		{
			await DeliverAsync(id, token);
		}
	}

	[LoggerMessage(4011, LogLevel.Warning, "Modeling audit delivery {RecordId} remains pending.")]
	private static partial void LogPending(ILogger logger, Guid recordId);
}
