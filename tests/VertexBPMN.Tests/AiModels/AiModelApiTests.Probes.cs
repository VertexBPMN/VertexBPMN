using System.Net;
using System.Text.Json;

namespace VertexBPMN.Tests.AiModels;

public sealed partial class AiModelApiTests
{
	[Theory]
	[InlineData("fixture", "Success")]
	[InlineData("auth", "Authentication")]
	[InlineData("network", "Network")]
	[InlineData("timeout", "Timeout")]
	[InlineData("unknown", "ModelNotFound")]
	[InlineData("rate-limit", "RateLimit")]
	[InlineData("server-error", "ProviderError")]
	public async Task ProbeClassifiesProviderRepliesAndPersistsTheMeasuredResultAsync(string model, string expectedStatus)
	{
		var connection = await CreateCloudAsync(model);
		var path = $"connections/{connection.GetProperty("id").GetGuid():D}";
		var before = host.ProbeCalls;
		var probe = await host.SendAsync(HttpMethod.Post, path + "/test", Admin, _tenant);
		Assert.Equal(HttpStatusCode.OK, probe.Status);
		var result = probe.Json;
		Assert.Equal(expectedStatus, result.GetProperty("status").GetString());
		var latency = result.GetProperty("latencyMs").GetInt32();
		Assert.True(latency >= 0);
		Assert.Equal(before + 1, host.ProbeCalls);
		if (expectedStatus == "RateLimit")
		{
			Assert.Equal(7, result.GetProperty("retryAfterSeconds").GetInt32());
		}
		var read = await host.SendAsync(HttpMethod.Get, path, Manager, _tenant);
		Assert.Equal(HttpStatusCode.OK, read.Status);
		Assert.Equal(expectedStatus, read.Json.GetProperty("lastTestStatus").GetString());
		Assert.Equal(latency, read.Json.GetProperty("lastTestLatencyMs").GetInt32());
		Assert.Equal(result.GetProperty("testedAt").GetDateTime(), read.Json.GetProperty("lastTestAt").GetDateTime());
	}

	[Fact]
	public async Task EleventhProbeIsRateLimitedBeforeNetworkWhileAnotherTenantCanProbeAsync()
	{
		var connection = await CreateCloudAsync();
		var path = $"connections/{connection.GetProperty("id").GetGuid():D}/test";
		var callsBefore = host.ProbeCalls;
		for (var i = 0; i < 10; i++)
		{
			Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Post, path, Admin, _tenant)).Status);
		}
		var limited = await host.SendAsync(HttpMethod.Post, path, Admin, _tenant);
		Assert.Equal(HttpStatusCode.TooManyRequests, limited.Status);
		Assert.InRange(limited.RetryAfter!.Value, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
		Assert.Equal(callsBefore + 10, host.ProbeCalls);
		var other = $"m4-{Guid.NewGuid():N}";
		var otherConnection = await host.SendAsync(HttpMethod.Post, "connections", Admin, other, Local());
		Assert.Equal(HttpStatusCode.Created, otherConnection.Status);
		var otherId = otherConnection.Json.GetProperty("id").GetGuid();
		var independent = await host.SendAsync(HttpMethod.Post, $"connections/{otherId:D}/test", Admin, other);
		Assert.Equal(HttpStatusCode.OK, independent.Status);
		Assert.Equal("Success", independent.Json.GetProperty("status").GetString());
		Assert.Equal(callsBefore + 11, host.ProbeCalls);
	}

	[Fact]
	public async Task ConsentLocalOnlyAndDisabledConnectionsStopUnauthorizedCallsAsync()
	{
		var connection = await CreateCloudAsync();
		var id = connection.GetProperty("id").GetGuid();
		var version = connection.GetProperty("version").GetInt64();
		var withoutConsent = await host.SendAsync(HttpMethod.Put, BindingPath, Admin, _tenant,
			new { connectionId = id, expectedVersion = 0 });
		Assert.Equal(HttpStatusCode.Conflict, withoutConsent.Status);
		var binding = await BindCloudAsync(id, version);
		Assert.Equal("registry-operator", binding.GetProperty("consentedBy").GetString());
		Assert.NotEqual(JsonValueKind.Null, binding.GetProperty("consentedAt").ValueKind);
		Assert.Contains(binding.GetProperty("dataClasses").EnumerateArray(), entry => entry.GetString() == "Beschreibungstext");
		var settings = await host.SendAsync(HttpMethod.Get, "settings", Manager, _tenant);
		var settingVersion = settings.Json.GetProperty("version").GetInt64();
		var localOnly = await host.SendAsync(HttpMethod.Put, "settings", Admin, _tenant, new { localOnly = true, expectedVersion = settingVersion });
		Assert.Equal(HttpStatusCode.OK, localOnly.Status);
		var listing = await host.SendAsync(HttpMethod.Get, "bindings", Manager, _tenant);
		Assert.Equal(3, listing.Json.GetArrayLength());
		var row = listing.Json.EnumerateArray().Single(e => e.GetProperty("featureKey").GetString() == Feature);
		Assert.True(row.GetProperty("isBlocked").GetBoolean());
		var before = host.ProbeCalls;
		Assert.Equal(HttpStatusCode.Conflict, (await host.SendAsync(HttpMethod.Post, $"connections/{id:D}/test", Admin, _tenant)).Status);
		Assert.Equal(before, host.ProbeCalls);
		var enabled = await host.SendAsync(HttpMethod.Put, "settings", Admin, _tenant,
			new { localOnly = false, expectedVersion = localOnly.Json.GetProperty("version").GetInt64() });
		Assert.Equal(HttpStatusCode.OK, enabled.Status);
		var fresh = await host.SendAsync(HttpMethod.Get, $"connections/{id:D}", Admin, _tenant);
		var disabled = await host.SendAsync(HttpMethod.Put, $"connections/{id:D}", Admin, _tenant,
			Cloud("Modell", "fixture", expectedVersion: fresh.Json.GetProperty("version").GetInt64(), enabled: false));
		Assert.Equal(HttpStatusCode.OK, disabled.Status);
		Assert.Equal(HttpStatusCode.Conflict, (await host.SendAsync(HttpMethod.Post, $"connections/{id:D}/test", Admin, _tenant)).Status);
		Assert.Equal(before, host.ProbeCalls);
	}
}
