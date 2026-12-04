using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Api.AiModels;

public sealed partial class AiModelConnectionService
{
	private static string? KeyForTarget(AiModelTarget target, string? provided, AiModelConnection? current)
	{
		if (target.Kind == "LocalEndpoint")
		{
			return provided is null ? null : throw UnexpectedKey();
		}
		if (provided is not null)
		{
			return NormalizeKey(provided);
		}
		if (current?.Kind != "ApiKey" || current.CredentialId is null || current.BaseUrl != target.BaseUri.AbsoluteUri)
		{
			throw new ModelingRequestException(400, "AI-MODEL-KEY-REQUIRED", "Für dieses Cloud-Ziel ist ein neuer API-Schlüssel erforderlich.");
		}
		return null;
	}

	private static string NormalizeKey(string? input)
	{
		var key = input?.Trim();
		if (key?.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) == true)
		{
			key = key["Bearer ".Length..].Trim();
		}
		if (string.IsNullOrEmpty(key) || key.Length > 16_384 || key.Any(ch => ch is < '!' or > '~'))
		{
			throw new ModelingRequestException(400, "AI-MODEL-KEY", "Bitte einen gültigen API-Schlüssel eingeben.");
		}
		return key;
	}

	private static ModelingRequestException UnexpectedKey() =>
		new(400, "AI-MODEL-LOCAL-KEY", "Ein API-Schlüssel ist nur für eine Cloud-Verbindung zulässig.");

	private async Task<CredentialMetadata?> ReadKeyMetadataAsync(AiModelConnection connection, CancellationToken token) =>
		connection.CredentialId is { } id ? await credentials.GetAsync(connection.TenantId, id, token) : null;

	private async Task<CredentialMetadata?> ExclusiveKeyAsync(AiModelConnection connection, CancellationToken token)
	{
		if (!connection.OwnsCredential || connection.CredentialId is null)
		{
			return null;
		}
		var key = await ReadKeyMetadataAsync(connection, token);
		if (key?.Type != AiModelProviderClient.CredentialType || key.TenantId != connection.TenantId || key.Id != connection.CredentialId)
		{
			return null;
		}
		var shared = await new AiModelQueries(database, connection.TenantId).Connections
			.AnyAsync(c => c.Id != connection.Id && c.CredentialId == key.Id, token);
		return shared ? null : key;
	}

	private async Task<CredentialMetadata> StoreKeyAsync(AiModelConnection connection, string key, CancellationToken token)
	{
		var tenant = connection.TenantId;
		var owned = await ExclusiveKeyAsync(connection, token);
		CredentialMetadata metadata;
		if (owned is not null)
		{
			var rotated = await credentials.RotateSecretAsync(tenant, owned.Id, new(AiModelProviderClient.SecretKey, key), token);
			if (!rotated)
			{
				throw CredentialChanged();
			}
			metadata = await credentials.GetAsync(tenant, owned.Id, token) ?? throw CredentialChanged();
		}
		else
		{
			var secrets = new Dictionary<string, string>(StringComparer.Ordinal) { [AiModelProviderClient.SecretKey] = key };
			metadata = await credentials.CreateAsync(tenant, new($"ai-model-{Guid.NewGuid():N}", AiModelProviderClient.CredentialType, null, secrets), token);
		}
		connection.CredentialId = metadata.Id;
		connection.OwnsCredential = true;
		connection.CredentialChangedAt = metadata.LastModified;
		return metadata;
	}

	private async Task RemoveKeyAsync(AiModelConnection connection, CancellationToken token)
	{
		var owned = await ExclusiveKeyAsync(connection, token);
		connection.CredentialId = null;
		connection.OwnsCredential = false;
		connection.CredentialChangedAt = null;
		if (owned is not null)
		{
			await credentials.DeleteAsync(connection.TenantId, owned.Id, token);
		}
	}

	private static ModelingRequestException CredentialChanged() =>
		new(409, "AI-MODEL-KEY-CHANGED", "Das Credential wurde zwischenzeitlich geändert. Bitte neu laden.");
}
