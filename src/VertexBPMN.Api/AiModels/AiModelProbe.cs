using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Sdk.AiModels;

namespace VertexBPMN.Api.AiModels;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Required constructor dependency of the public MVC controller.")]
public sealed class AiModelProbe(BpmnDbContext database, AiModelUsagePolicy policy, AiModelProviderFactory clients,
	AiModelMutation mutations, TimeProvider clock)
{
	internal async Task<AiModelTestResult> TestAsync(string tenant, string subject, Guid id, CancellationToken token)
	{
		_ = await policy.ResolveTestAsync(tenant, id, token);
		var queries = new AiModelQueries(database, tenant);
		await ReserveAsync(queries, tenant, token);
		var connection = await policy.ResolveTestAsync(tenant, id, token);
		var started = clock.GetTimestamp();
		var testedAt = clock.GetUtcNow().UtcDateTime;
		var status = "Success";
		int? retryAfter = null;
		try
		{
			await clients.Create(connection).ProbeAsync(token);
		}
		catch (AiModelProviderException error)
		{
			status = error.Failure.ToString();
			if (error.RetryAfter is { } wait)
			{
				retryAfter = (int)Math.Min(int.MaxValue, Math.Ceiling(wait.TotalSeconds));
			}
		}

		var result = new AiModelTestResult(status, (int)clock.GetElapsedTime(started).TotalMilliseconds, testedAt, retryAfter);
		return await mutations.CommitAsync(tenant, subject, async () =>
		{
			// A slower probe must not overwrite a newer result or the state of a changed target.
			await queries.Connections.Where(c => c.Id == id && c.Version == connection.Version && (c.LastTestAt == null || c.LastTestAt <= testedAt))
				.ExecuteUpdateAsync(u => u.SetProperty(c => c.LastTestAt, testedAt)
					.SetProperty(c => c.LastTestStatus, result.Status).SetProperty(c => c.LastTestLatencyMs, result.LatencyMs), token);
			return result;
		}, _ => ("ai-model.connection.tested", id.ToString("D")), token);
	}

	private async Task ReserveAsync(AiModelQueries queries, string tenant, CancellationToken token)
	{
		while (true)
		{
			token.ThrowIfCancellationRequested();
			var now = clock.GetUtcNow();
			var original = await queries.Settings.AsNoTracking().Select(s => s.TestRequestTicksJson).SingleOrDefaultAsync(token);
			var ticks = JsonSerializer.Deserialize<List<long>>(original ?? "[]") ?? throw new JsonException();
			ticks.RemoveAll(t => t <= now.AddMinutes(-1).UtcTicks);
			if (ticks.Count >= 10)
			{
				throw new ModelingRequestException(429, "AI-MODEL-QUOTA", "Höchstens zehn Verbindungstests pro Mandant und Minute sind möglich.");
			}
			ticks.Add(now.UtcTicks);
			var updated = JsonSerializer.Serialize(ticks);
			if (original is not null)
			{
				if (await queries.Settings.Where(s => s.TestRequestTicksJson == original)
					.ExecuteUpdateAsync(u => u.SetProperty(s => s.TestRequestTicksJson, updated), token) == 1)
				{
					return;
				}
				continue;
			}
			var row = database.AiTenantSettings.Add(new AiTenantSettings { TenantId = tenant, TestRequestTicksJson = updated });
			try
			{
				await database.SaveChangesAsync(token);
				return;
			}
			catch (DbUpdateException)
			{
				row.State = EntityState.Detached;
				if (!await queries.Settings.AnyAsync(token))
				{
					throw;
				}
			}
		}
	}
}
