using System.Net;
using System.Net.Http.Json;

namespace VertexBPMN.Tests.Modeling;

public sealed partial class ModelingTransportTests
{
	private static readonly string[] ToolNames =
	[
		"modeling_list_definitions", "modeling_get_definition", "modeling_create_draft",
		"modeling_validate", "modeling_preview_operations", "modeling_request_approval"
	];
	private static readonly string[] Identities = ["ReadOnly", "ProcessManager", "Admin", "anonymous"];
	public static TheoryData<string, string> ToolRoles =>
		new(from name in ToolNames from role in Identities select (name, role));

	[Fact]
	public async Task McpNegotiatesSixTypedToolsAndReturnsToolErrors()
	{
		await using var transport = host.Transport("ReadOnly");
		await using var client = await ModelContextProtocol.Client.McpClient.CreateAsync(transport, cancellationToken: Token);
		var tools = await client.ListToolsAsync(cancellationToken: Token);
		Assert.Equal(ToolNames.Order(StringComparer.Ordinal), tools.Select(t => t.Name).Order(StringComparer.Ordinal), StringComparer.Ordinal);
		Assert.All(tools, tool =>
		{
			Assert.Equal("object", tool.ProtocolTool.InputSchema.GetProperty("type").GetString());
			Assert.Equal(IsReadOnlyTool(tool.Name), tool.ProtocolTool.Annotations?.ReadOnlyHint == true);
		});
		Assert.DoesNotContain(tools, tool => tool.Name.Contains("deploy", StringComparison.OrdinalIgnoreCase));
		var missing = await client.CallToolAsync("modeling_get_definition", new Dictionary<string, object?>(StringComparer.Ordinal)
		{
			["id"] = Guid.NewGuid()
		}, cancellationToken: Token);
		Assert.True(missing.IsError);
	}

	[Theory]
	[MemberData(nameof(ToolRoles))]
	public async Task McpEnforcesAuthorizationForEveryTool(string tool, string role)
	{
		if (role == "anonymous")
		{
			using var http = new HttpClient();
			using var response = await http.PostAsJsonAsync(host.McpEndpoint, new
			{
				jsonrpc = "2.0",
				id = 1,
				method = "tools/call",
				@params = new { name = tool, arguments = new { } }
			}, Token);
			Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
			return;
		}
		var args = new Dictionary<string, object?>(StringComparer.Ordinal);
		if (tool == "modeling_get_definition")
		{
			args["id"] = await DeployDefinitionAsync(host.Sdk());
		}
		if (tool is "modeling_validate" or "modeling_preview_operations" or "modeling_request_approval")
		{
			var draft = await host.Sdk().CreateModelingDraftAsync("Rechnung prüfen", Token);
			args["id"] = draft.Id;
			if (tool == "modeling_preview_operations")
			{
				args["operations"] = Array.Empty<object>();
			}
			if (tool == "modeling_request_approval")
			{
				args["revision"] = draft.Revision;
			}
		}
		if (tool == "modeling_create_draft")
		{
			args["description"] = "Rechnung prüfen";
		}
		await using var transport = host.Transport(role);
		await using var client = await ModelContextProtocol.Client.McpClient.CreateAsync(transport, cancellationToken: Token);
		var result = await client.CallToolAsync(tool, args, cancellationToken: Token);
		Assert.Equal(role == "ReadOnly" && !IsReadOnlyTool(tool), result.IsError == true);
	}

	private static bool IsReadOnlyTool(string name) => name is not ("modeling_request_approval" or "modeling_create_draft");
}
