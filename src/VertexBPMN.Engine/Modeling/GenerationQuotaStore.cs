using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Engine.Modeling;

internal static class GenerationQuotaStore
{
	internal static async Task ReserveAsync(BpmnDbContext database, string tenant, int limit, TimeProvider clock, CancellationToken token)
	{
		while (true)
		{
			token.ThrowIfCancellationRequested();
			var now = clock.GetUtcNow();
			var threshold = now.AddHours(-1).UtcTicks;
			var row = await database.ModelingGenerationQuotas.SingleOrDefaultAsync(q => q.TenantId == tenant, token);
			var inserting = row is null;
			row ??= database.ModelingGenerationQuotas.Add(new ModelingGenerationQuota { TenantId = tenant }).Entity;
			var recent = JsonSerializer.Deserialize<List<long>>(row.RequestTicksJson)!;
			recent.RemoveAll(t => t <= threshold);
			if (recent.Count >= limit)
			{
				throw new ModelingRequestException(429, "MODEL-QUOTA", "Das Stundenkontingent des Mandanten ist ausgeschöpft.");
			}
			recent.Add(now.UtcTicks);
			row.RequestTicksJson = JsonSerializer.Serialize(recent);
			row.Revision++;
			try
			{
				await database.SaveChangesAsync(token);
				return;
			}
			catch (DbUpdateConcurrencyException)
			{
				database.Entry(row).State = EntityState.Detached;
			}
			catch (DbUpdateException) when (inserting)
			{
				database.Entry(row).State = EntityState.Detached;
				if (!await database.ModelingGenerationQuotas.AnyAsync(q => q.TenantId == tenant, token))
				{
					throw;
				}
			}
		}
	}
}
