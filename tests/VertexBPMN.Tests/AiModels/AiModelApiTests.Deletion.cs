using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.AiModels;

public sealed partial class AiModelApiTests
{
	private static readonly string[] VersionedConnectionOperations = ["update", "key", "delete"];

	[Fact]
	public async Task BoundConnectionCannotBeDeletedAndItsCredentialRemainsUsableAsync()
	{
		var connection = await CreateCloudAsync();
		var id = connection.GetProperty("id").GetGuid();
		await BindCloudAsync(id, connection.GetProperty("version").GetInt64());
		var path = $"connections/{id:D}";
		var fresh = await host.SendAsync(HttpMethod.Get, path, Admin, _tenant);
		var deletion = await host.SendAsync(HttpMethod.Delete, $"{path}?expectedVersion={Version(fresh)}", Admin, _tenant);
		Assert.Equal(HttpStatusCode.Conflict, deletion.Status);
		var probe = await host.SendAsync(HttpMethod.Post, path + "/test", Admin, _tenant);
		Assert.Equal(HttpStatusCode.OK, probe.Status);
		Assert.Equal("Success", probe.Json.GetProperty("status").GetString());
	}

	[Fact]
	public async Task StaleEditsAndStaleDeletionCannotChangeTheStoredVersionOrKeyAsync()
	{
		var connection = await CreateCloudAsync();
		var id = connection.GetProperty("id").GetGuid();
		var path = $"connections/{id:D}";
		var old = connection.GetProperty("version").GetInt64();
		var updated = await host.SendAsync(HttpMethod.Put, path, Admin, _tenant, Cloud("Neu", "fixture", expectedVersion: old));
		Assert.Equal(HttpStatusCode.OK, updated.Status);
		foreach (var operation in VersionedConnectionOperations)
		{
			var call = Operation(operation, id, old, 0);
			Assert.Equal(HttpStatusCode.Conflict, (await host.SendAsync(call.Method, call.Path, Admin, _tenant, call.Payload)).Status);
		}
		var preserved = await host.SendAsync(HttpMethod.Get, path, Admin, _tenant);
		Assert.Equal(Version(updated), Version(preserved));
		Assert.Equal("Neu", preserved.Json.GetProperty("name").GetString());
		Assert.True(preserved.Json.GetProperty("hasKey").GetBoolean());
		Assert.Equal(HttpStatusCode.NoContent,
			(await host.SendAsync(HttpMethod.Delete, $"{path}?expectedVersion={Version(preserved)}", Admin, _tenant)).Status);
		Assert.Equal(HttpStatusCode.NotFound, (await host.SendAsync(HttpMethod.Get, path, Admin, _tenant)).Status);
	}

	[Theory]
	[InlineData("borrowed")]
	[InlineData("other-tenant")]
	public async Task DeletingAConnectionPreservesCredentialsItDoesNotOwnAsync(string relationship)
	{
		var own = await CreateCloudAsync();
		var id = own.GetProperty("id").GetGuid();
		var credentialTenant = relationship == "borrowed" ? _tenant : $"m4-{Guid.NewGuid():N}";
		string credentialId;
		await using (var setup = host.Scope())
		{
			var credentials = setup.ServiceProvider.GetRequiredService<ICredentialService>();
			var credential = await credentials.CreateAsync(credentialTenant, new CredentialWriteRequest(
				"Bestehender Schlüssel", "ai-model-api-key", null, new Dictionary<string, string>(StringComparer.Ordinal)
				{
					["apiKey"] = Guid.NewGuid().ToString("N")
				}), Token);
			credentialId = credential.Id;
			var db = setup.ServiceProvider.GetRequiredService<BpmnDbContext>();
			var saved = await db.AiModelConnections.SingleAsync(c => c.TenantId == _tenant && c.Id == id, Token);
			saved.CredentialId = credentialId;
			saved.OwnsCredential = relationship == "other-tenant";
			await db.SaveChangesAsync(Token);
		}
		var result = await host.SendAsync(HttpMethod.Delete, $"connections/{id:D}?expectedVersion={own.GetProperty("version").GetInt64()}", Admin, _tenant);
		Assert.Equal(HttpStatusCode.NoContent, result.Status);
		await using var verify = host.Scope();
		var store = verify.ServiceProvider.GetRequiredService<ICredentialService>();
		Assert.NotNull(await store.GetAsync(credentialTenant, credentialId, Token));
	}

	[Theory]
	[InlineData("https://models.example:8443/v1/")]
	[InlineData("https://models.example/other-provider/")]
	public async Task ChangingCloudTargetsRequiresAFreshKeyAndDetachesTheOriginalCredentialAsync(string replacementAddress)
	{
		var original = await CreateCloudAsync();
		var id = original.GetProperty("id").GetGuid();
		var version = original.GetProperty("version").GetInt64();
		var path = $"connections/{id:D}";
		string? previousCredential;
		await using (var before = host.Scope())
		{
			var db = before.ServiceProvider.GetRequiredService<BpmnDbContext>();
			previousCredential = (await db.AiModelConnections.SingleAsync(c => c.TenantId == _tenant && c.Id == id, Token)).CredentialId;
			Assert.NotNull(previousCredential);
		}
		var changed = new
		{
			name = "Zweites Ziel",
			kind = "ApiKey",
			protocol = "openai-chat",
			model = "fixture",
			baseUrl = replacementAddress,
			expectedVersion = version
		};
		Assert.Equal(HttpStatusCode.BadRequest, (await host.SendAsync(HttpMethod.Put, path, Admin, _tenant, changed)).Status);
		var replacementKey = Guid.NewGuid().ToString("N");
		var replacement = await host.SendAsync(HttpMethod.Put, path, Admin, _tenant, new
		{
			changed.name,
			changed.kind,
			changed.protocol,
			changed.model,
			changed.baseUrl,
			changed.expectedVersion,
			apiKey = replacementKey
		});
		Assert.Equal(HttpStatusCode.OK, replacement.Status);
		Assert.False(replacement.Body.Contains(replacementKey, StringComparison.Ordinal));
		await using var after = host.Scope();
		var database = after.ServiceProvider.GetRequiredService<BpmnDbContext>();
		var saved = await database.AiModelConnections.SingleAsync(c => c.TenantId == _tenant && c.Id == id, Token);
		Assert.NotEqual(previousCredential, saved.CredentialId, StringComparer.Ordinal);
		Assert.False(await database.Credentials.AnyAsync(c => c.Id == previousCredential, Token));
	}
}
