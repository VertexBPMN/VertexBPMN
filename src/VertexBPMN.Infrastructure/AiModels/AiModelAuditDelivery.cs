using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Infrastructure.Persistence.Services;

namespace VertexBPMN.Infrastructure.AiModels;

public sealed partial class AiModelAuditDelivery(IServiceScopeFactory scopes, TimeProvider clock, ILogger<AiModelAuditDelivery> logger)
{
	public const string Resource = "AiModelRegistry";

	public Guid Stage(BpmnDbContext db, string tenant, string subject, string action, string resourceId)
	{
		ArgumentNullException.ThrowIfNull(db);
		ArgumentException.ThrowIfNullOrWhiteSpace(tenant);
		ArgumentException.ThrowIfNullOrWhiteSpace(subject);
		if (tenant.Length > 64 || tenant.AsSpan().Trim().Length != tenant.Length || subject.Length > 512)
		{
			throw new ArgumentException("Ungültige Identität für das Auditprotokoll.");
		}
		var valid = action switch
		{
			"ai-model.connection.created" or "ai-model.connection.updated" or "ai-model.connection.deleted" or
				"ai-model.connection.key-replaced" or "ai-model.connection.tested" => Guid.TryParseExact(resourceId, "D", out var id) && resourceId == id.ToString("D"),
			"ai-model.binding.assigned" or "ai-model.binding.consented" or "ai-model.binding.unbound" or
				"ai-model.binding.revoked" => resourceId is AiModelFeatures.Generate or AiModelFeatures.Change or AiModelFeatures.ChatRouting,
			"ai-model.settings.updated" => resourceId == "settings",
			_ => false
		};
		if (!valid)
		{
			throw new ArgumentException("Ungültige Aktion oder Ressourcenkennung für das Auditprotokoll.");
		}
		var record = new AiModelAuditRecord
		{
			Id = Guid.NewGuid(),
			TenantId = tenant,
			UserId = subject,
			Action = action,
			ResourceId = resourceId,
			TimestampUtcTicks = clock.GetUtcNow().UtcTicks
		};
		db.AiModelAuditRecords.Add(record);
		return record.Id;
	}

	public async Task DeliverAsync(Guid eventId, CancellationToken token)
	{
		try
		{
			await using var scope = scopes.CreateAsyncScope();
			var source = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
			var record = await source.AiModelAuditRecords.AsNoTracking().SingleOrDefaultAsync(row => row.Id == eventId, token);
			if (record is null)
			{
				return;
			}
			var central = scope.ServiceProvider.GetRequiredService<ProcessMiningEventDbContext>();
			var writer = scope.ServiceProvider.GetRequiredService<IAuditLogService>();
			var correlationId = $"ai-model-{record.Id:N}";
			await using (var transaction = await central.Database.BeginTransactionAsync(IsolationLevel.Serializable, token))
			{
				if (!await central.AuditLogs.AnyAsync(row => row.Resource == Resource && row.CorrelationId == correlationId, token))
				{
					await writer.RecordAsync(new AuditLog
					{
						Resource = Resource,
						ResourceId = record.ResourceId,
						CorrelationId = correlationId,
						UserId = record.UserId,
						TenantId = record.TenantId,
						Action = record.Action,
						Timestamp = new DateTimeOffset(record.TimestampUtcTicks, TimeSpan.Zero),
						StatusCode = 200
					}, token);
				}
				await transaction.CommitAsync(token);
			}
			await source.AiModelAuditRecords.Where(row => row.Id == eventId && row.TenantId == record.TenantId).ExecuteDeleteAsync(token);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			LogPending(logger, eventId);
		}
	}

	internal async Task DrainAsync(CancellationToken token)
	{
		await using var scope = scopes.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
		if (!await db.FeatureFlags.AnyAsync(flag => flag.Name == "ai-models", token))
		{
			return;
		}
		var pending = await db.AiModelAuditRecords.AsNoTracking().OrderBy(row => row.TimestampUtcTicks).ThenBy(row => row.Id)
			.Select(row => row.Id).Take(32).ToArrayAsync(token);
		foreach (var eventId in pending)
		{
			await DeliverAsync(eventId, token);
		}
	}

	[LoggerMessage(4013, LogLevel.Warning, "Registry audit delivery {EventId} remains pending.")]
	private static partial void LogPending(ILogger logger, Guid eventId);
}
