using System.Net;
using System.Text.Json;
using VertexBPMN.Infrastructure.AiModels;

namespace VertexBPMN.Tests.AiModels;

public sealed partial class AiModelApiTests(AiModelApiFixture host) : IClassFixture<AiModelApiFixture>
{
	private const string Admin = "Admin";
	private const string Manager = "ProcessManager";
	private const string Reader = "ReadOnly";
	private const string Feature = AiModelFeatures.Generate;
	private const string BindingPath = "bindings/" + Feature;
	private static readonly string[] AllRoles = [Admin, Manager, Reader];
	private static readonly string[] ForeignObjectOperations = ["get", "update", "key", "delete", "test", "bind", "revoke", "unbind"];
	private static readonly string[] AllOperations =
		["list", "get", "create", "update", "delete", "key", "test", "bindings", "bind", "unbind", "revoke", "settings", "set-settings"];
	private readonly string _tenant = $"m4-{Guid.NewGuid():N}";
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	public static TheoryData<string, string> RolesByOperation =>
		new(from role in AllRoles from operation in AllOperations select (role, operation));

	[Theory]
	[MemberData(nameof(RolesByOperation))]
	public async Task EnforcesRolesForEveryRegistryOperationAsync(string role, string operation)
	{
		var connection = await CreateCloudAsync();
		var connectionId = connection.GetProperty("id").GetGuid();
		var version = connection.GetProperty("version").GetInt64();
		const int initialBindingVersion = 0;
		long bindingVersion = initialBindingVersion;
		if (operation is "unbind" or "revoke")
		{
			var binding = await BindCloudAsync(connectionId, version);
			bindingVersion = binding.GetProperty("version").GetInt64();
		}
		var call = Operation(operation, connectionId, version, bindingVersion);
		var response = await host.SendAsync(call.Method, call.Path, role, _tenant, call.Payload);
		var authorized = role == Admin || (role == Manager && call.Method == HttpMethod.Get);
		Assert.Equal(authorized ? call.Success : HttpStatusCode.Forbidden, response.Status);
	}

	[Fact]
	public async Task AllEndpointsRespectDisabledFlagAndTenantIdentityAsync()
	{
		var calls = AllOperations.Select(op => Operation(op, Guid.NewGuid(), 1, 0)).ToArray();
		foreach (var call in calls)
		{
			var missingTenant = await host.SendAsync(call.Method, call.Path, Admin, null, call.Payload);
			Assert.Equal(HttpStatusCode.Forbidden, missingTenant.Status);
			var separator = call.Path.Contains('?', StringComparison.Ordinal) ? '&' : '?';
			var foreign = await host.SendAsync(call.Method, call.Path + separator + "tenantId=foreign", Admin, _tenant, call.Payload);
			Assert.Equal(HttpStatusCode.Forbidden, foreign.Status);
		}
		await host.SetFlagAsync(false);
		try
		{
			foreach (var call in calls)
			{
				var response = await host.SendAsync(call.Method, call.Path, Admin, _tenant, call.Payload);
				Assert.Equal(HttpStatusCode.ServiceUnavailable, response.Status);
			}
		}
		finally
		{
			await host.SetFlagAsync(true);
		}
	}

	[Fact]
	public async Task OnlyTheOwningTenantCanReadChangeUseOrDeleteAConnectionAsync()
	{
		var connection = await CreateCloudAsync();
		var id = connection.GetProperty("id").GetGuid();
		var version = connection.GetProperty("version").GetInt64();
		var binding = await BindCloudAsync(id, version);
		var other = $"m4-{Guid.NewGuid():N}";
		foreach (var name in ForeignObjectOperations)
		{
			var call = Operation(name, id, version, binding.GetProperty("version").GetInt64());
			var response = await host.SendAsync(call.Method, call.Path, Admin, other, call.Payload);
			Assert.True(response.Status is HttpStatusCode.NotFound or HttpStatusCode.Conflict,
				$"Fremder Mandant erhielt {(int)response.Status} für {name}.");
		}
		var visible = await host.SendAsync(HttpMethod.Get, "connections", Admin, other);
		Assert.Equal(HttpStatusCode.OK, visible.Status);
		Assert.Empty(visible.Json.EnumerateArray());
		var foreignBindings = await host.SendAsync(HttpMethod.Get, "bindings", Admin, other);
		Assert.Equal(HttpStatusCode.OK, foreignBindings.Status);
		Assert.All(foreignBindings.Json.EnumerateArray(), entry => Assert.Equal(JsonValueKind.Null, entry.GetProperty("connectionId").ValueKind));
		var stillBound = await host.SendAsync(HttpMethod.Get, "bindings", Admin, _tenant);
		Assert.Contains(stillBound.Json.EnumerateArray(), row => row.GetProperty("featureKey").GetString() == Feature &&
			row.GetProperty("connectionId").GetGuid() == id);
	}

	[Fact]
	public async Task OpenApiPublishesEveryRegistryEndpointAsync()
	{
		var content = await host.Backend.GetByteArrayAsync("/api/swagger/v1/swagger.json", Token);
		using var swagger = JsonDocument.Parse(content);
		var paths = swagger.RootElement.GetProperty("paths");
		var published = paths.EnumerateObject().Where(p => p.Name.StartsWith("/api/ai-models/", StringComparison.Ordinal))
			.SelectMany(p => p.Value.EnumerateObject().Where(member => member.Name is "get" or "post" or "put" or "delete")
				.Select(member => member.Name + " " + p.Name)).ToHashSet(StringComparer.Ordinal);
		foreach (var name in AllOperations)
		{
			var id = Guid.NewGuid();
			var call = Operation(name, id, 1, 1);
			var resource = call.Path.Split('?', 2)[0].Replace(id.ToString("D"), "{id}", StringComparison.Ordinal)
				.Replace(Feature, "{featureKey}", StringComparison.Ordinal);
			var endpoint = call.Method.Method.ToLowerInvariant() + " /api/ai-models/" + resource;
			Assert.Contains(endpoint, published);
		}
		Assert.Equal(AllOperations.Length, published.Count);
		var destination = Environment.GetEnvironmentVariable("VERTEXBPMN_TEST_OPENAPI_EXPORT");
		if (!string.IsNullOrWhiteSpace(destination))
		{
			await File.WriteAllBytesAsync(destination, content, Token);
		}
	}

	private async Task<JsonElement> CreateCloudAsync(string model = "fixture", string? key = null)
	{
		var response = await host.SendAsync(HttpMethod.Post, "connections", Admin, _tenant, Cloud("Modell", model, key ?? Guid.NewGuid().ToString("N")));
		Assert.Equal(HttpStatusCode.Created, response.Status);
		return response.Json;
	}

	private async Task<JsonElement> BindCloudAsync(Guid id, long connectionVersion)
	{
		var response = await host.SendAsync(HttpMethod.Put, BindingPath, Admin, _tenant,
			new { connectionId = id, expectedVersion = 0, consentedConnectionVersion = connectionVersion });
		Assert.Equal(HttpStatusCode.OK, response.Status);
		return response.Json;
	}

	private static object Cloud(string name, string model, string? apiKey = null, long? expectedVersion = null, bool enabled = true) => new
	{
		name,
		kind = "ApiKey",
		protocol = "openai-chat",
		baseUrl = "https://models.example/v1/",
		model,
		apiKey,
		enabled,
		expectedVersion
	};

	private static object Local(string name = "Lokal", string model = "fixture") => new
	{
		name,
		kind = "LocalEndpoint",
		protocol = "ollama",
		baseUrl = "http://127.0.0.1:11434/",
		model
	};

	private static RegistryCall Operation(string operation, Guid id, long version, long bindingVersion)
	{
		var path = $"connections/{id:D}";
		return operation switch
		{
			"list" => new(HttpMethod.Get, "connections"),
			"get" => new(HttpMethod.Get, path),
			"create" => new(HttpMethod.Post, "connections", Local(), HttpStatusCode.Created),
			"update" => new(HttpMethod.Put, path, Cloud("Bearbeitet", "fixture", expectedVersion: version)),
			"delete" => new(HttpMethod.Delete, $"{path}?expectedVersion={version}", Success: HttpStatusCode.NoContent),
			"key" => new(HttpMethod.Put, path + "/key", new { apiKey = Guid.NewGuid().ToString("N"), expectedVersion = version }),
			"test" => new(HttpMethod.Post, path + "/test"),
			"bindings" => new(HttpMethod.Get, "bindings"),
			"bind" => new(HttpMethod.Put, BindingPath, new { connectionId = id, expectedVersion = 0, consentedConnectionVersion = version }),
			"unbind" => new(HttpMethod.Delete, $"{BindingPath}?expectedVersion={bindingVersion}", Success: HttpStatusCode.NoContent),
			"revoke" => new(HttpMethod.Delete, $"{BindingPath}/consent?expectedVersion={bindingVersion}"),
			"settings" => new(HttpMethod.Get, "settings"),
			"set-settings" => new(HttpMethod.Put, "settings", new { localOnly = true, expectedVersion = 0 }),
			_ => throw new ArgumentOutOfRangeException(nameof(operation))
		};
	}

	private sealed record RegistryCall(HttpMethod Method, string Path, object? Payload = null, HttpStatusCode Success = HttpStatusCode.OK);
}
