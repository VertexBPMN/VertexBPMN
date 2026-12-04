using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Sdk.AiModels;

namespace VertexBPMN.Api.AiModels;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Required constructor dependency of the public MVC controller.")]
public sealed class AiModelAssignments(BpmnDbContext database, AiModelUsagePolicy policy)
{
	private static readonly string[] Features = [AiModelFeatures.Generate, AiModelFeatures.Change, AiModelFeatures.ChatRouting];

	internal async Task<AiModelSettings> GetSettingsAsync(string tenant, CancellationToken token) =>
		await new AiModelQueries(database, tenant).Settings.AsNoTracking().Select(s => new AiModelSettings(s.LocalOnly, s.Version))
			.SingleOrDefaultAsync(token) ?? new(false, 0);

	internal async Task<AiModelSettings> SetSettingsAsync(string tenant, AiModelSettingsWrite request, CancellationToken token)
	{
		var row = await new AiModelQueries(database, tenant).Settings.SingleOrDefaultAsync(token);
		CheckVersion(row?.Version, request.ExpectedVersion);
		if (row is null)
		{
			row = database.AiTenantSettings.Add(new AiTenantSettings { TenantId = tenant }).Entity;
		}
		else
		{
			row.Version++;
		}
		row.LocalOnly = request.LocalOnly;
		return new(row.LocalOnly, row.Version);
	}

	internal async Task<IReadOnlyList<AiModelBindingInfo>> ListAsync(string tenant, CancellationToken token)
	{
		var queries = new AiModelQueries(database, tenant);
		var rows =
			from binding in queries.Bindings.AsNoTracking()
			join connection in queries.Connections.AsNoTracking() on binding.ConnectionId equals connection.Id
			select new { Binding = binding, Connection = connection };
		var assignments = await rows.ToDictionaryAsync(r => r.Binding.FeatureKey, StringComparer.Ordinal, token);
		var localOnly = await queries.Settings.AnyAsync(s => s.LocalOnly, token);
		return Features.Select(key => assignments.TryGetValue(key, out var item)
			? Describe(key, item.Binding, item.Connection, localOnly) : Describe(key, null, null, localOnly)).ToArray();
	}

	internal async Task<AiModelBindingInfo> SetAsync(string tenant, string subject, string feature, AiModelBindingWrite request, CancellationToken token)
	{
		var queries = new AiModelQueries(database, tenant);
		var existing = await queries.Bindings.SingleOrDefaultAsync(b => b.FeatureKey == feature, token);
		CheckVersion(existing?.Version, request.ExpectedVersion);
		var binding = await policy.StageBindingAsync(tenant, feature, request.ConnectionId, subject, request.ConsentedConnectionVersion, token);
		return await DescribeCurrentAsync(queries, binding, token);
	}

	internal async Task<AiModelBindingInfo> RevokeAsync(string tenant, string feature, long expectedVersion, CancellationToken token)
	{
		var queries = new AiModelQueries(database, tenant);
		var binding = await GetExistingAsync(queries, feature, expectedVersion, token);
		await policy.StageConsentRevocationAsync(tenant, feature, token);
		return await DescribeCurrentAsync(queries, binding, token);
	}

	internal async Task UnbindAsync(string tenant, string feature, long expectedVersion, CancellationToken token)
	{
		var queries = new AiModelQueries(database, tenant);
		database.AiFeatureBindings.Remove(await GetExistingAsync(queries, feature, expectedVersion, token));
	}

	private static async Task<AiFeatureBinding> GetExistingAsync(AiModelQueries queries, string feature, long version, CancellationToken token)
	{
		_ = AiModelFeatures.DataClasses(feature);
		var binding = await queries.Bindings.SingleOrDefaultAsync(b => b.FeatureKey == feature, token)
			?? throw new AiModelUsageException(AiModelUsageFailure.UnknownBinding);
		CheckVersion(binding.Version, version);
		return binding;
	}

	private static async Task<AiModelBindingInfo> DescribeCurrentAsync(AiModelQueries queries, AiFeatureBinding binding, CancellationToken token)
	{
		var connection = await queries.Connections.SingleAsync(c => c.Id == binding.ConnectionId, token);
		return Describe(binding.FeatureKey, binding, connection, await queries.Settings.AnyAsync(s => s.LocalOnly, token));
	}

	private static AiModelBindingInfo Describe(string key, AiFeatureBinding? binding, AiModelConnection? connection, bool localOnly)
	{
		var classes = AiModelFeatures.DataClasses(key);
		var cloud = connection?.Kind == "ApiKey";
		var needsConsent = cloud && binding is not null && !AiModelUsagePolicy.HasConsent(binding, classes);
		return new(key, binding?.ConnectionId, binding?.Version ?? 0, binding?.ConsentedAt, binding?.ConsentedBy, classes,
			needsConsent, connection is { Enabled: false } || needsConsent || (cloud && localOnly));
	}

	private static void CheckVersion(long? version, long expected)
	{
		if ((version ?? 0) != expected)
		{
			throw new ModelingRequestException(409, "AI-MODEL-VERSION", "Der Eintrag wurde geändert. Bitte neu laden.");
		}
	}
}
