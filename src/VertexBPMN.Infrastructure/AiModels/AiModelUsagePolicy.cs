using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Infrastructure.AiModels;

public sealed partial class AiModelUsagePolicy(BpmnDbContext database, TimeProvider clock)
{
	private const int MaxConsentJsonLength = 2048;

	/// <summary>Reads the current authorization for each completion. Only an unbound feature may fall back.</summary>
	public async Task<AiModelConnection?> ResolveAsync(string tenantId, string featureKey, CancellationToken token)
	{
		var dataClasses = AiModelFeatures.DataClasses(featureKey);
		if (featureKey == AiModelFeatures.ChatRouting)
		{
			throw new AiModelUsageException(AiModelUsageFailure.ReservedFeature);
		}
		var queries = new AiModelQueries(database, tenantId);
		var assignments =
			from binding in queries.Bindings.AsNoTracking()
			where binding.FeatureKey == featureKey
			join connection in queries.Connections.AsNoTracking() on binding.ConnectionId equals connection.Id into targets
			from target in targets.DefaultIfEmpty()
			select new { Binding = binding, Connection = target, LocalOnly = queries.Settings.Any(s => s.LocalOnly) };
		var assignment = await assignments.SingleOrDefaultAsync(token);
		if (assignment is null)
		{
			return null;
		}
		var selected = assignment.Connection ?? throw new AiModelUsageException(AiModelUsageFailure.UnknownConnection);
		CheckUsage(selected, assignment.LocalOnly);
		if (selected.Kind == "ApiKey" && !HasConsent(assignment.Binding, dataClasses))
		{
			throw new AiModelUsageException(AiModelUsageFailure.ConsentRequired);
		}
		return selected;
	}

	public async Task<AiModelConnection> ResolveTestAsync(string tenantId, Guid connectionId, CancellationToken token)
	{
		var queries = new AiModelQueries(database, tenantId);
		var target = await queries.Connections.AsNoTracking().Where(c => c.Id == connectionId)
			.Select(c => new { Connection = c, LocalOnly = queries.Settings.Any(s => s.LocalOnly) })
			.SingleOrDefaultAsync(token) ?? throw new AiModelUsageException(AiModelUsageFailure.UnknownConnection);
		CheckUsage(target.Connection, target.LocalOnly);
		return target.Connection;
	}

	private static void CheckUsage(AiModelConnection connection, bool localOnly)
	{
		AiModelTarget.ValidateProtocol(connection.Kind, connection.Protocol);
		if (!connection.Enabled)
		{
			throw new AiModelUsageException(AiModelUsageFailure.DisabledConnection);
		}
		if (localOnly && connection.Kind == "ApiKey")
		{
			throw new AiModelUsageException(AiModelUsageFailure.LocalOnly);
		}
	}

	public static bool HasConsent(AiFeatureBinding binding, IReadOnlyList<string> expected)
	{
		ArgumentNullException.ThrowIfNull(binding);
		ArgumentNullException.ThrowIfNull(expected);
		if (binding.ConsentedAt is null || string.IsNullOrWhiteSpace(binding.ConsentedBy) || binding.ConsentedDataClasses.Length > MaxConsentJsonLength)
		{
			return false;
		}
		try
		{
			var stored = JsonSerializer.Deserialize<string[]>(binding.ConsentedDataClasses);
			return stored?.SequenceEqual(expected, StringComparer.Ordinal) == true;
		}
		catch (JsonException)
		{
			return false;
		}
	}
}
