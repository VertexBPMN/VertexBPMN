using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Infrastructure.AiModels;

public sealed partial class AiModelUsagePolicy
{
	/// <summary>Stages an assignment. The caller commits it with its audit event.</summary>
	public async Task<AiFeatureBinding> StageBindingAsync(string tenantId, string featureKey, Guid connectionId,
		string adminSubject, long? consentedConnectionVersion, CancellationToken token)
	{
		var dataClasses = AiModelFeatures.DataClasses(featureKey);
		if (string.IsNullOrWhiteSpace(adminSubject) || adminSubject.Length > 512)
		{
			throw new AiModelUsageException(AiModelUsageFailure.InvalidSubject);
		}
		var queries = new AiModelQueries(database, tenantId);
		var connection = await queries.Connections.SingleOrDefaultAsync(c => c.Id == connectionId, token)
			?? throw new AiModelUsageException(AiModelUsageFailure.UnknownConnection);
		CheckUsage(connection, await queries.Settings.AnyAsync(s => s.LocalOnly, token));
		var isCloud = connection.Kind == "ApiKey";
		if (isCloud)
		{
			if (consentedConnectionVersion is null)
			{
				throw new AiModelUsageException(AiModelUsageFailure.ConsentRequired);
			}
			if (consentedConnectionVersion != connection.Version)
			{
				throw new AiModelUsageException(AiModelUsageFailure.StaleConsent);
			}
		}

		var binding = await queries.Bindings.SingleOrDefaultAsync(b => b.FeatureKey == featureKey, token);
		if (binding is null)
		{
			binding = new AiFeatureBinding { TenantId = tenantId, FeatureKey = featureKey };
			database.AiFeatureBindings.Add(binding);
		}
		else
		{
			binding.Version++;
		}
		binding.ConnectionId = connectionId;
		binding.ConsentedAt = isCloud ? clock.GetUtcNow().UtcDateTime : null;
		binding.ConsentedBy = isCloud ? adminSubject : null;
		binding.ConsentedDataClasses = isCloud ? JsonSerializer.Serialize(dataClasses) : "[]";
		// Participate in the same optimistic lock as a target edit, including the first assignment.
		connection.Version++;
		return binding;
	}

	public async Task StageConsentRevocationAsync(string tenantId, string featureKey, CancellationToken token)
	{
		_ = AiModelFeatures.DataClasses(featureKey);
		var queries = new AiModelQueries(database, tenantId);
		var binding = await queries.Bindings.SingleOrDefaultAsync(b => b.FeatureKey == featureKey, token)
			?? throw new AiModelUsageException(AiModelUsageFailure.UnknownBinding);
		if (!await queries.Connections.AnyAsync(c => c.Id == binding.ConnectionId && c.Kind == "ApiKey", token))
		{
			throw new AiModelUsageException(AiModelUsageFailure.InvalidConnection);
		}
		Revoke(binding);
	}

	public async Task<AiModelConnection> StageConnectionTargetAsync(string tenantId, Guid connectionId, AiModelTarget target, CancellationToken token)
	{
		ArgumentNullException.ThrowIfNull(target);
		ArgumentNullException.ThrowIfNull(target.BaseUri);
		var baseUrl = target.BaseUri.AbsoluteUri;
		AiModelTarget.ValidateProtocol(target.Kind, target.Protocol);
		var queries = new AiModelQueries(database, tenantId);
		var connection = await queries.Connections.SingleOrDefaultAsync(c => c.Id == connectionId, token)
			?? throw new AiModelUsageException(AiModelUsageFailure.UnknownConnection);
		var changed = connection.Kind != target.Kind || connection.Protocol != target.Protocol ||
			connection.BaseUrl != baseUrl || connection.Model != target.Model;
		if (changed)
		{
			var bindings = await queries.Bindings.Where(b => b.ConnectionId == connection.Id).ToListAsync(token);
			if (connection.Kind != target.Kind && bindings.Count != 0)
			{
				throw new AiModelUsageException(AiModelUsageFailure.BoundKindChange);
			}
			if (connection.Kind == "ApiKey")
			{
				foreach (var binding in bindings)
				{
					Revoke(binding);
				}
			}
			connection.Kind = target.Kind;
			connection.Protocol = target.Protocol;
			connection.BaseUrl = baseUrl;
			connection.Model = target.Model;
		}
		connection.Version++;
		connection.UpdatedAt = clock.GetUtcNow().UtcDateTime;
		return connection;
	}

	private static void Revoke(AiFeatureBinding binding)
	{
		binding.ConsentedAt = null;
		binding.ConsentedBy = null;
		binding.ConsentedDataClasses = "[]";
		binding.Version++;
	}
}
