using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.AiModels;

public sealed partial class AiModelApiTests
{
	[Theory]
	[InlineData("registry")]
	[InlineData("borrowed")]
	public async Task RotatingThroughTheCredentialApiUpdatesTheConnectionAndInvalidatesItsProbeAsync(string ownership)
	{
		var connection = await CreateCloudAsync();
		var id = connection.GetProperty("id").GetGuid();
		var path = $"connections/{id:D}";
		var credentialId = await PrepareRotationAsync(id, ownership);
		var tested = await host.SendAsync(HttpMethod.Post, path + "/test", Admin, _tenant);
		Assert.Equal("Success", tested.Json.GetProperty("status").GetString());
		var before = await host.SendAsync(HttpMethod.Get, path, Manager, _tenant);
		var sdk = host.Sdk(Admin, _tenant);
		await sdk.RotateCredentialSecretAsync(credentialId, AiModelProviderClient.SecretKey, Guid.NewGuid().ToString("N"), _tenant, Token);
		var credential = Assert.Single(await sdk.ListCredentialsAsync(_tenant, Token), row => row.Id == credentialId);
		var detail = await host.SendAsync(HttpMethod.Get, path, Manager, _tenant);
		var listing = await host.SendAsync(HttpMethod.Get, "connections", Manager, _tenant);
		var listed = Assert.Single(listing.Json.EnumerateArray(), row => row.GetProperty("id").GetGuid() == id);
		foreach (var row in new[] { detail.Json, listed })
		{
			Assert.Equal(credential.LastModified, row.GetProperty("keyChangedAt").GetDateTime());
			Assert.True(row.GetProperty("keyChangedAt").GetDateTime() > before.Json.GetProperty("keyChangedAt").GetDateTime());
			Assert.True(row.GetProperty("hasKey").GetBoolean());
			Assert.Equal(Version(before) + 1, row.GetProperty("version").GetInt64());
			Assert.Equal(JsonValueKind.Null, row.GetProperty("lastTestAt").ValueKind);
			Assert.Equal(JsonValueKind.Null, row.GetProperty("lastTestStatus").ValueKind);
			Assert.Equal(JsonValueKind.Null, row.GetProperty("lastTestLatencyMs").ValueKind);
		}

		var replaced = await host.SendAsync(HttpMethod.Put, path + "/key", Admin, _tenant,
			new { apiKey = Guid.NewGuid().ToString("N"), expectedVersion = Version(detail) });
		Assert.Equal(HttpStatusCode.OK, replaced.Status);
		Assert.Equal(Version(detail) + 1, Version(replaced));
	}

	[Fact]
	public async Task CredentialMetadataAndOtherSecretsPreserveTheKeyTimestampAndProbeAsync()
	{
		var connection = await CreateCloudAsync();
		var id = connection.GetProperty("id").GetGuid();
		var path = $"connections/{id:D}";
		var credentialId = await PrepareRotationAsync(id, "registry");
		var tested = await host.SendAsync(HttpMethod.Post, path + "/test", Admin, _tenant);
		Assert.Equal("Success", tested.Json.GetProperty("status").GetString());
		var before = await host.SendAsync(HttpMethod.Get, path, Manager, _tenant);
		await host.Sdk(Admin, _tenant).RotateCredentialSecretAsync(credentialId, "otherKey", Guid.NewGuid().ToString("N"), _tenant, Token);
		await using var scope = host.Scope();
		var credentials = scope.ServiceProvider.GetRequiredService<ICredentialService>();
		Assert.True(await credentials.UpdateMetadataAsync(_tenant, credentialId, new("Neuer Name", AiModelProviderClient.CredentialType, null), Token));
		var after = await host.SendAsync(HttpMethod.Get, path, Manager, _tenant);
		Assert.Equal(Version(before), Version(after));
		Assert.Equal(before.Json.GetProperty("keyChangedAt").GetDateTime(), after.Json.GetProperty("keyChangedAt").GetDateTime());
		Assert.Equal(before.Json.GetProperty("lastTestAt").GetDateTime(), after.Json.GetProperty("lastTestAt").GetDateTime());
		Assert.Equal("Success", after.Json.GetProperty("lastTestStatus").GetString());
	}

	private async Task<string> PrepareRotationAsync(Guid connectionId, string ownership)
	{
		await using var scope = host.Scope();
		var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
		var connection = await db.AiModelConnections.SingleAsync(c => c.TenantId == _tenant && c.Id == connectionId, Token);
		if (ownership == "borrowed")
		{
			var secrets = new Dictionary<string, string>(StringComparer.Ordinal) { [AiModelProviderClient.SecretKey] = Guid.NewGuid().ToString("N") };
			var external = await host.Sdk(Admin, _tenant).CreateCredentialAsync("Externer Schlüssel", AiModelProviderClient.CredentialType,
				secrets, tenantId: _tenant, cancellationToken: Token);
			Assert.NotNull(external);
			connection.CredentialId = external.Id;
			connection.OwnsCredential = false;
		}
		connection.CredentialChangedAt = DateTime.UnixEpoch;
		await db.SaveChangesAsync(Token);
		return connection.CredentialId!;
	}
}
