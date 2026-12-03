using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Infrastructure.Persistence.Services;

namespace VertexBPMN.Tests.AiModels;

public sealed partial class AiModelApiTests
{
	private static readonly string[] PrivateFields = ["apiKey", "credentialId", "protectedValues", "tenantId"];

	[Fact]
	public async Task LifecycleAuditsEachMutationOnceAndNeverReturnsOrLogsTheKeyAsync()
	{
		var initial = Guid.NewGuid().ToString("N");
		var rotated = Guid.NewGuid().ToString("N");
		var traces = new ConcurrentQueue<string>();
		host.Trace.Entries = traces;
		try
		{
			var created = await SendAsync(HttpMethod.Post, "connections", Cloud("Cloud", "auth", initial), HttpStatusCode.Created);
			var row = created.Json;
			var id = row.GetProperty("id").GetGuid();
			var path = $"connections/{id:D}";
			AssertPublicKeyMetadata(row);
			var updated = await SendAsync(HttpMethod.Put, path, Cloud("Neu", "auth", expectedVersion: Version(created)));
			var replaced = await SendAsync(HttpMethod.Put, path + "/key", new { apiKey = rotated, expectedVersion = Version(updated) });
			Assert.True(replaced.Json.GetProperty("hasKey").GetBoolean());
			var tested = await SendAsync(HttpMethod.Post, path + "/test");
			Assert.Equal("Authentication", tested.Json.GetProperty("status").GetString());
			var promptMessages = host.LastProbeMessages;
			Assert.NotNull(promptMessages);
			var fresh = await SendAsync(HttpMethod.Get, path);
			var assigned = await SendAsync(HttpMethod.Put, BindingPath, new { connectionId = id, expectedVersion = 0, consentedConnectionVersion = Version(fresh) });
			var revoked = await SendAsync(HttpMethod.Delete, $"{BindingPath}/consent?expectedVersion={Version(assigned)}");
			Assert.True(revoked.Json.GetProperty("isBlocked").GetBoolean());
			await SendAsync(HttpMethod.Delete, $"{BindingPath}?expectedVersion={Version(revoked)}", expected: HttpStatusCode.NoContent);

			var local = await SendAsync(HttpMethod.Post, "connections", Local(), HttpStatusCode.Created);
			var localId = local.Json.GetProperty("id").GetGuid();
			Assert.False(local.Json.GetProperty("hasKey").GetBoolean());
			Assert.Equal(JsonValueKind.Null, local.Json.GetProperty("keyChangedAt").ValueKind);
			var localBinding = await SendAsync(HttpMethod.Put, BindingPath, new { connectionId = localId, expectedVersion = 0 });
			Assert.False(localBinding.Json.GetProperty("isBlocked").GetBoolean());
			var settings = await SendAsync(HttpMethod.Get, "settings");
			await SendAsync(HttpMethod.Put, "settings", new { localOnly = true, expectedVersion = Version(settings) });
			await SendAsync(HttpMethod.Get, "connections");
			await SendAsync(HttpMethod.Get, "bindings");
			fresh = await SendAsync(HttpMethod.Get, path);
			await SendAsync(HttpMethod.Delete, $"{path}?expectedVersion={Version(fresh)}", expected: HttpStatusCode.NoContent);

			await VerifyAuditAndLogsAsync(promptMessages, traces, HasSecret);
		}
		finally
		{
			host.Trace.Entries = null;
		}

		bool HasSecret(string value) => value.Contains(initial, StringComparison.Ordinal) || value.Contains(rotated, StringComparison.Ordinal);

		async Task<RegistryResponse> SendAsync(HttpMethod method, string path, object? body = null, HttpStatusCode expected = HttpStatusCode.OK)
		{
			var result = await host.SendAsync(method, path, Admin, _tenant, body);
			Assert.Equal(expected, result.Status);
			Assert.False(HasSecret(result.Body));
			return result;
		}
	}

	private static void AssertPublicKeyMetadata(JsonElement row)
	{
		Assert.True(row.GetProperty("hasKey").GetBoolean());
		Assert.NotEqual(JsonValueKind.Null, row.GetProperty("keyChangedAt").ValueKind);
		foreach (var property in PrivateFields)
		{
			Assert.False(row.TryGetProperty(property, out _));
		}
	}

	private async Task VerifyAuditAndLogsAsync(string promptMessages, ConcurrentQueue<string> traces, Func<string, bool> hasSecret)
	{
		await using var scope = host.Scope();
		var audit = scope.ServiceProvider.GetRequiredService<ProcessMiningEventDbContext>();
		var entries = await audit.AuditLogs.AsNoTracking().Where(e => e.TenantId == _tenant).OrderBy(e => e.Id).ToArrayAsync(Token);
		var events = entries.Where(entry => entry.Resource == "AiModelRegistry").ToArray();
		Assert.Equal(["ai-model.connection.created", "ai-model.connection.updated", "ai-model.connection.key-replaced",
			"ai-model.connection.tested", "ai-model.binding.consented", "ai-model.binding.revoked", "ai-model.binding.unbound",
			"ai-model.connection.created", "ai-model.binding.assigned", "ai-model.settings.updated", "ai-model.connection.deleted"],
			events.Select(entry => entry.Action), StringComparer.Ordinal);
		Assert.All(events, entry => Assert.Equal("registry-operator", entry.UserId));
		Assert.False(hasSecret(JsonSerializer.Serialize(entries)));
		Assert.All(entries, entry => Assert.False(entry.DetailsJson?.Contains(promptMessages, StringComparison.Ordinal) == true));
		Assert.NotEmpty(traces);
		var traceLeaks = traces.Count(line => hasSecret(line) || line.Contains(promptMessages, StringComparison.Ordinal));
		Assert.Equal(0, traceLeaks);
		var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
		Assert.False(await db.Credentials.AnyAsync(credential => credential.TenantId == _tenant, Token));
	}

	private static long Version(RegistryResponse result) => result.Json.GetProperty("version").GetInt64();
}
