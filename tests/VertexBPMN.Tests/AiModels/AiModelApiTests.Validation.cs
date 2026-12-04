using System.Net;
using System.Text.Json;

namespace VertexBPMN.Tests.AiModels;

public sealed partial class AiModelApiTests
{
	private static readonly string[] TestResultFields = ["lastTestAt", "lastTestLatencyMs", "lastTestStatus"];

	[Theory]
	[InlineData("missing-key")]
	[InlineData("control-character")]
	[InlineData("local-key")]
	[InlineData("timeout")]
	[InlineData("name")]
	[InlineData("model")]
	[InlineData("url")]
	[InlineData("unknown-protocol")]
	public async Task RejectsInvalidConnectionDefinitionsWithoutPersistingThemAsync(string fault)
	{
		var key = Guid.NewGuid().ToString("N");
		var cloud = fault != "local-key";
		var request = new
		{
			name = fault == "name" ? " " : "Verbindung",
			model = fault == "model" ? " " : "fixture",
			kind = cloud ? "ApiKey" : "LocalEndpoint",
			protocol = fault == "unknown-protocol" ? "unknown" : "openai-chat",
			baseUrl = fault switch
			{
				"local-key" => "http://127.0.0.1/",
				"url" => "http://models.example/",
				_ => "https://models.example/v1/"
			},
			apiKey = fault switch { "missing-key" => null, "control-character" => key + "\ninvalid", _ => key },
			timeoutSeconds = fault == "timeout" ? 0 : 7
		};
		var create = await host.SendAsync(HttpMethod.Post, "connections", Admin, _tenant, request);
		Assert.Equal(HttpStatusCode.BadRequest, create.Status);
		Assert.False(create.Body.Contains(key, StringComparison.Ordinal));
		var read = await host.SendAsync(HttpMethod.Get, "connections", Admin, _tenant);
		Assert.Empty(read.Json.EnumerateArray());
	}

	[Fact]
	public async Task DuplicateNamesUnknownFeaturesAndStaleSettingsAreReportedAsync()
	{
		var record = await host.SendAsync(HttpMethod.Post, "connections", Admin, _tenant, Local());
		Assert.Equal(HttpStatusCode.Created, record.Status);
		Assert.Equal(HttpStatusCode.Conflict, (await host.SendAsync(HttpMethod.Post, "connections", Admin, _tenant, Local())).Status);
		var id = record.Json.GetProperty("id").GetGuid();
		var key = await host.SendAsync(HttpMethod.Put, $"connections/{id:D}/key", Admin, _tenant,
			new { apiKey = Guid.NewGuid().ToString("N"), expectedVersion = Version(record) });
		Assert.Equal(HttpStatusCode.BadRequest, key.Status);
		var unknown = await host.SendAsync(HttpMethod.Put, "bindings/nonexistent", Admin, _tenant, new { connectionId = id, expectedVersion = 0 });
		Assert.Equal(HttpStatusCode.NotFound, unknown.Status);
		var update = await host.SendAsync(HttpMethod.Put, "settings", Admin, _tenant, new { localOnly = true, expectedVersion = 0 });
		Assert.Equal(HttpStatusCode.OK, update.Status);
		var stale = await host.SendAsync(HttpMethod.Put, "settings", Admin, _tenant, new { localOnly = false, expectedVersion = 0 });
		Assert.Equal(HttpStatusCode.Conflict, stale.Status);
		Assert.True((await host.SendAsync(HttpMethod.Get, "settings", Admin, _tenant)).Json.GetProperty("localOnly").GetBoolean());
	}

	[Fact]
	public async Task MissingLocalOnlyValueCannotTurnOffAnExistingRestrictionAsync()
	{
		var active = await host.SendAsync(HttpMethod.Put, "settings", Admin, _tenant, new { localOnly = true, expectedVersion = 0 });
		Assert.Equal(HttpStatusCode.OK, active.Status);
		var incomplete = await host.SendAsync(HttpMethod.Put, "settings", Admin, _tenant, new { expectedVersion = Version(active) });
		Assert.Equal(HttpStatusCode.BadRequest, incomplete.Status);
		var saved = await host.SendAsync(HttpMethod.Get, "settings", Admin, _tenant);
		Assert.Equal(HttpStatusCode.OK, saved.Status);
		Assert.True(saved.Json.GetProperty("localOnly").GetBoolean());
		Assert.Equal(Version(active), Version(saved));
	}

	[Fact]
	public async Task RenamingPreservesTheLastProbeAndReplacingTheKeyClearsItAsync()
	{
		var record = await CreateCloudAsync();
		var path = $"connections/{record.GetProperty("id").GetGuid():D}";
		var probe = await host.SendAsync(HttpMethod.Post, path + "/test", Admin, _tenant);
		Assert.Equal(HttpStatusCode.OK, probe.Status);
		var fresh = await host.SendAsync(HttpMethod.Get, path, Admin, _tenant);
		var renamed = await host.SendAsync(HttpMethod.Put, path, Admin, _tenant, Cloud("Neu", "fixture", expectedVersion: Version(fresh)));
		Assert.Equal(HttpStatusCode.OK, renamed.Status);
		Assert.Equal("Success", renamed.Json.GetProperty("lastTestStatus").GetString());
		var rotated = await host.SendAsync(HttpMethod.Put, path + "/key", Admin, _tenant,
			new { apiKey = Guid.NewGuid().ToString("N"), expectedVersion = Version(renamed) });
		Assert.Equal(HttpStatusCode.OK, rotated.Status);
		foreach (var field in TestResultFields)
		{
			Assert.Equal(JsonValueKind.Null, rotated.Json.GetProperty(field).ValueKind);
		}
	}
}
