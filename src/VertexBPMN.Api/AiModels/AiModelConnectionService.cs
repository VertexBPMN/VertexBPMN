using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Sdk.AiModels;

namespace VertexBPMN.Api.AiModels;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Required constructor dependency of the public MVC controller.")]
public sealed partial class AiModelConnectionService(BpmnDbContext database, AiModelEndpointValidator endpoints,
	AiModelUsagePolicy usage, ICredentialService credentials, TimeProvider clock)
{
	internal async Task<IReadOnlyList<AiModelConnectionInfo>> ListAsync(string tenant, CancellationToken token)
	{
		var rows = await new AiModelQueries(database, tenant).Connections.AsNoTracking()
			.OrderBy(c => c.Name).ThenBy(c => c.Id).ToListAsync(token);
		var keys = rows.Any(c => c.CredentialId is not null)
			? (await credentials.ListAsync(tenant, token)).Where(c => c.TenantId == tenant)
				.ToDictionary(c => c.Id, StringComparer.Ordinal)
			: new Dictionary<string, CredentialMetadata>(StringComparer.Ordinal);
		return rows.Select(c => Describe(c, c.CredentialId is { } id ? keys.GetValueOrDefault(id) : null)).ToArray();
	}

	internal async Task<AiModelConnectionInfo> GetAsync(string tenant, Guid id, CancellationToken token)
	{
		var connection = await FindAsync(tenant, id, token);
		return Describe(connection, await ReadKeyMetadataAsync(connection, token));
	}

	internal async Task<AiModelConnectionInfo> CreateAsync(string tenant, AiModelConnectionWrite request, CancellationToken token)
	{
		CheckVersion(0, request.ExpectedVersion ?? 0);
		var target = await ValidateTargetAsync(request, token);
		var connection = new AiModelConnection
		{
			TenantId = tenant,
			Kind = target.Kind,
			Protocol = target.Protocol,
			BaseUrl = target.BaseUri.AbsoluteUri,
			Model = target.Model,
			CreatedAt = clock.GetUtcNow().UtcDateTime
		};
		connection.UpdatedAt = connection.CreatedAt;
		await SetPropertiesAsync(connection, request, token);
		var key = KeyForTarget(target, request.ApiKey, null);
		var metadata = key is null ? null : await StoreKeyAsync(connection, key, token);
		database.AiModelConnections.Add(connection);
		return Describe(connection, metadata);
	}

	internal async Task<AiModelConnectionInfo> UpdateAsync(string tenant, Guid id, AiModelConnectionWrite request, CancellationToken token)
	{
		var connection = await FindAsync(tenant, id, token);
		CheckVersion(connection.Version, request.ExpectedVersion);
		var target = await ValidateTargetAsync(request, token);
		var key = KeyForTarget(target, request.ApiKey, connection);
		var addressChanged = connection.BaseUrl != target.BaseUri.AbsoluteUri;
		var newCredentialRequired = connection.Kind == "ApiKey" && addressChanged;
		var testInputsChanged = addressChanged || key is not null || connection.Kind != target.Kind ||
			connection.Protocol != target.Protocol || connection.Model != target.Model ||
			connection.TimeoutSeconds != request.TimeoutSeconds || connection.ReasoningEffort != NormalizeEffort(request.ReasoningEffort);
		await SetPropertiesAsync(connection, request, token);
		await usage.StageConnectionTargetAsync(tenant, id, target, token);
		if (testInputsChanged)
		{
			AiModelProbeState.Invalidate(database, connection);
		}
		if (target.Kind == "LocalEndpoint" || newCredentialRequired)
		{
			// A completion still targeting the old address must never resolve the replacement secret.
			await RemoveKeyAsync(connection, token);
		}
		var metadata = key is null ? await ReadKeyMetadataAsync(connection, token) : await StoreKeyAsync(connection, key, token);
		return Describe(connection, metadata);
	}

	internal async Task<AiModelConnectionInfo> ReplaceKeyAsync(string tenant, Guid id, AiModelKeyWrite request, CancellationToken token)
	{
		var connection = await FindAsync(tenant, id, token);
		CheckVersion(connection.Version, request.ExpectedVersion);
		if (connection.Kind != "ApiKey")
		{
			throw UnexpectedKey();
		}
		var key = NormalizeKey(request.ApiKey);
		connection.Version++;
		connection.UpdatedAt = clock.GetUtcNow().UtcDateTime;
		AiModelProbeState.Invalidate(database, connection);
		return Describe(connection, await StoreKeyAsync(connection, key, token));
	}

	internal async Task DeleteAsync(string tenant, Guid id, long expectedVersion, CancellationToken token)
	{
		var connection = await FindAsync(tenant, id, token);
		CheckVersion(connection.Version, expectedVersion);
		if (await new AiModelQueries(database, tenant).Bindings.AnyAsync(b => b.ConnectionId == id, token))
		{
			throw new ModelingRequestException(409, "AI-MODEL-BOUND", "Bitte vor dem Entfernen die Zuordnungen dieser Verbindung lösen.");
		}
		await RemoveKeyAsync(connection, token);
		database.AiModelConnections.Remove(connection);
	}

	private async Task<AiModelConnection> FindAsync(string tenant, Guid id, CancellationToken token) =>
		await new AiModelQueries(database, tenant).Connections.SingleOrDefaultAsync(c => c.Id == id, token)
			?? throw new AiModelUsageException(AiModelUsageFailure.UnknownConnection);

	private async Task<AiModelTarget> ValidateTargetAsync(AiModelConnectionWrite request, CancellationToken token)
	{
		AiModelTarget.ValidateProtocol(request.Kind, request.Protocol);
		var model = RequiredText(request.Model, 256);
		var address = RequiredText(request.BaseUrl, 2048);
		var uri = await endpoints.ValidateAsync(address, request.Kind, token);
		if (uri.AbsoluteUri.Length > 2048)
		{
			throw InvalidConfiguration();
		}
		return new(request.Kind, request.Protocol, uri, model);
	}

	private async Task SetPropertiesAsync(AiModelConnection connection, AiModelConnectionWrite request, CancellationToken token)
	{
		var name = RequiredText(request.Name, 128);
		if (await new AiModelQueries(database, connection.TenantId).Connections.AnyAsync(c => c.Name == name && c.Id != connection.Id, token))
		{
			throw new ModelingRequestException(409, "AI-MODEL-NAME", "Eine Modellverbindung mit diesem Namen ist bereits vorhanden.");
		}
		if (request.TimeoutSeconds is <= 0)
		{
			throw InvalidConfiguration();
		}
		connection.Name = name;
		connection.ReasoningEffort = NormalizeEffort(request.ReasoningEffort);
		connection.TimeoutSeconds = request.TimeoutSeconds;
		connection.Enabled = request.Enabled;
	}

	private static string? NormalizeEffort(string? effort) =>
		string.IsNullOrWhiteSpace(effort) ? null : RequiredText(effort, 32);

	private static void CheckVersion(long current, long? expected)
	{
		if (current != expected)
		{
			throw new ModelingRequestException(409, "AI-MODEL-VERSION", "Der Eintrag wurde geändert. Bitte neu laden.");
		}
	}

	private static string RequiredText(string? input, int maxLength)
	{
		var value = input?.Trim();
		if (string.IsNullOrEmpty(value) || value.Length > maxLength || value.Any(char.IsControl))
		{
			throw InvalidConfiguration();
		}
		return value;
	}

	private static ModelingRequestException InvalidConfiguration() =>
		new(400, "AI-MODEL-CONFIG", "Bitte Namen, Modell, Basisadresse und die optionalen Modellparameter prüfen.");

	private static AiModelConnectionInfo Describe(AiModelConnection c, CredentialMetadata? key)
	{
		var hasKey = c.Kind == "ApiKey" && key?.TenantId == c.TenantId && key.Id == c.CredentialId &&
			key.Type == AiModelProviderClient.CredentialType && key.SecretKeys.Contains(AiModelProviderClient.SecretKey, StringComparer.Ordinal);
		return new(c.Id, c.Name, c.Kind, c.Protocol, c.BaseUrl, c.Model, c.ReasoningEffort, c.TimeoutSeconds, c.Enabled,
			hasKey, hasKey ? c.CredentialChangedAt : null, c.LastUsedAt, c.LastTestAt, c.LastTestStatus,
			c.LastTestLatencyMs, c.CreatedAt, c.UpdatedAt, c.Version);
	}
}
