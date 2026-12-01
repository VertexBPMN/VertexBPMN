using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using VertexBPMN.Sdk;
using VertexBPMN.Sdk.Modeling;

namespace VertexBPMN.Tests.Modeling;

public sealed partial class ModelingTransportTests(ModelingTransportFixture host) : IClassFixture<ModelingTransportFixture>
{
	private static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task UnboundServiceTaskRemainsInspectableAcrossHttp()
	{
		var sdk = host.Sdk();
		var draft = await sdk.CreateModelingDraftAsync("Serviceaufgabe", Token);
		var issue = Assert.Single(await sdk.ValidateModelingDraftAsync(draft.Id, Token));
		Assert.Equal(("MODEL-SERVICE-UNBOUND", "review"), (issue.Code, issue.ElementId));
		Assert.Equal(issue, Assert.Single(draft.Diagnostics));
		var denied = await Assert.ThrowsAsync<HttpRequestException>(() => sdk.RequestModelingApprovalAsync(draft.Id, 1, Token));
		Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
	}

	[Fact]
	public async Task PreviewConvertsGatewayFlowConditionAndUnknownOperations()
	{
		var sdk = host.Sdk();
		var draft = await sdk.CreateModelingDraftAsync("Rechnung", Token);
		var preview = await sdk.PreviewModelingOperationsAsync(draft.Id,
		[
			new("CreateGateway", "choice", ProcessId: "invoice", GatewayType: "exclusiveGateway"),
			new("ConnectElements", "branch", SourceId: "choice", TargetId: "review"),
			new("UpdateCondition", "branch", Expression: "amount > 1000")
		], Token);
		Assert.Empty(preview.Diagnostics);
		Assert.Equal(["branch", "choice"], preview.Added, StringComparer.Ordinal);
		var invalid = await sdk.PreviewModelingOperationsAsync(draft.Id, [new("Unknown", "s")], Token);
		Assert.Equal("EDIT-TYPE", Assert.Single(invalid.Diagnostics).Code);
		Assert.Equal(draft.BpmnXml, invalid.BpmnXml);
	}

	[Fact]
	public async Task TypedSdkExercisesEverySuccessfulRestContract()
	{
		var sdk = host.Sdk();
		var draft = await sdk.CreateModelingDraftAsync("Rechnung prüfen", Token);
		Assert.Equal("Draft", draft.State);
		Assert.Equal(draft.BpmnXml, (await sdk.GetModelingDraftAsync(draft.Id, Token)).BpmnXml);
		Assert.Empty(await sdk.ValidateModelingDraftAsync(draft.Id, Token));
		var preview = await sdk.PreviewModelingOperationsAsync(draft.Id,
			[new ModelingOperation("AddTask", "extra", ProcessId: "invoice", Name: "Zweitprüfung")], Token);
		Assert.Empty(preview.Diagnostics);
		Assert.Equal(["extra"], preview.Added, StringComparer.Ordinal);
		Assert.Contains("Zweitprüfung", preview.BpmnXml, StringComparison.Ordinal);
		Assert.DoesNotContain("Zweitprüfung", (await sdk.GetModelingDraftAsync(draft.Id, Token)).BpmnXml, StringComparison.Ordinal);
		var submitted = await sdk.RequestModelingApprovalAsync(draft.Id, draft.Revision, Token);
		Assert.Equal("Validated", submitted.State);
		var approved = await host.Sdk(subject: "reviewer").ApproveModelingDraftAsync(draft.Id, submitted.Revision, Token);
		Assert.Equal("Approved", approved.State);
		var deployed = await sdk.DeployModelingDraftAsync(draft.Id, approved.Revision, Token);
		Assert.Equal("Deployed", deployed.State);
		var definition = await sdk.GetModelingDefinitionAsync(deployed.DeployedDefinitionId!.Value, Token);
		Assert.Equal("invoice", definition.Key);
		Assert.Contains("BPMNDiagram", definition.BpmnXml, StringComparison.Ordinal);
		var list = await sdk.ListModelingDefinitionsAsync(cancellationToken: Token);
		Assert.Contains(list, item => item.Id == definition.Id && item.BpmnXml is null);
		var other = await sdk.CreateModelingDraftAsync("Anderen Entwurf prüfen", Token);
		Assert.Equal("Rejected", (await sdk.RejectModelingDraftAsync(other.Id, other.Revision, Token)).State);
	}

	[Theory]
	[InlineData("create", 400)]
	[InlineData("get", 404)]
	[InlineData("validate", 404)]
	[InlineData("preview", 404)]
	[InlineData("request-approval", 409)]
	[InlineData("approve", 409)]
	[InlineData("reject", 409)]
	[InlineData("deploy", 409)]
	[InlineData("definitions", 400)]
	[InlineData("definition", 404)]
	public async Task RestErrorsReachSdkWithExpectedStatus(string action, int expected)
	{
		var sdk = host.Sdk();
		var id = Guid.NewGuid();
		if (action is "request-approval" or "approve" or "reject" or "deploy")
		{
			id = (await sdk.CreateModelingDraftAsync("Freigabe prüfen", Token)).Id;
		}
		var error = await Assert.ThrowsAsync<HttpRequestException>(() => action switch
		{
			"create" => (Task)sdk.CreateModelingDraftAsync("", Token),
			"get" => sdk.GetModelingDraftAsync(id, Token),
			"validate" => sdk.ValidateModelingDraftAsync(id, Token),
			"preview" => sdk.PreviewModelingOperationsAsync(id, [], Token),
			"request-approval" => sdk.RequestModelingApprovalAsync(id, 0, Token),
			"approve" => sdk.ApproveModelingDraftAsync(id, 1, Token),
			"reject" => sdk.RejectModelingDraftAsync(id, 0, Token),
			"deploy" => sdk.DeployModelingDraftAsync(id, 1, Token),
			"definitions" => sdk.ListModelingDefinitionsAsync(limit: 101, cancellationToken: Token),
			"definition" => sdk.GetModelingDefinitionAsync(id, Token),
			_ => throw new InvalidOperationException("Unbekannter Vertragsfall.")
		});
		Assert.Equal((HttpStatusCode)expected, error.StatusCode);
	}

	[Fact]
	public async Task DisabledFeatureReturnsProblemDetailsAndBlocksMcpHandshake()
	{
		await host.SetFlagAsync(false);
		try
		{
			using var request = new HttpRequestMessage(HttpMethod.Get, "api/modeling/definitions");
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.Token("ReadOnly"));
			using var response = await host.Backend.SendAsync(request, Token);
			Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
			Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
			using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
			Assert.Equal("MODEL-FLAG-OFF", problem.RootElement.GetProperty("code").GetString());
			await using var transport = host.Transport("ReadOnly");
			await Assert.ThrowsAnyAsync<Exception>(() => ModelContextProtocol.Client.McpClient.CreateAsync(transport, cancellationToken: Token));
		}
		finally
		{
			await host.SetFlagAsync(true);
		}
	}

	[Fact]
	public async Task DefinitionXmlIsIsolatedFromOtherTenants()
	{
		var sdk = host.Sdk();
		var definition = await DeployDefinitionAsync(sdk);
		var other = host.Sdk("Admin", "modeling-other");
		var denied = await Assert.ThrowsAsync<HttpRequestException>(() => other.GetModelingDefinitionAsync(definition, Token));
		Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
		Assert.DoesNotContain(await other.ListModelingDefinitionsAsync(cancellationToken: Token), d => d.Id == definition);
	}

	[Fact]
	public async Task OpenApiExposesTheModelingOperationsInTheSnapshot()
	{
		using var response = await host.Backend.GetAsync("/api/swagger/v1/swagger.json", Token);
		response.EnsureSuccessStatusCode();
		var document = JsonNode.Parse(await response.Content.ReadAsStringAsync(Token))!.AsObject();
		var paths = document["paths"]!.AsObject().Where(entry => entry.Key.StartsWith("/api/modeling/", StringComparison.Ordinal)).ToArray();
		Assert.Equal(13, paths.Length);
		var snapshot = JsonNode.Parse(await File.ReadAllTextAsync(SnapshotPath(), Token))!;
		Assert.True(JsonNode.DeepEquals(document["paths"], snapshot["paths"]));
		Assert.True(JsonNode.DeepEquals(document["components"]!["schemas"], snapshot["components"]!["schemas"]));
	}

	private static string SnapshotPath()
	{
		for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
		{
			var path = Path.Combine(dir.FullName, "src", "VertexBPMN.Api", "Contracts", "openapi.json");
			if (File.Exists(path))
			{
				return path;
			}
		}
		throw new FileNotFoundException("OpenAPI-Snapshot nicht gefunden.");
	}

	private static async Task<Guid> DeployDefinitionAsync(VertexBpmnClient sdk)
	{
		var draft = await sdk.CreateModelingDraftAsync("Rechnung prüfen", Token);
		await sdk.RequestModelingApprovalAsync(draft.Id, 1, Token);
		await sdk.ApproveModelingDraftAsync(draft.Id, 2, Token);
		return (await sdk.DeployModelingDraftAsync(draft.Id, 3, Token)).DeployedDefinitionId!.Value;
	}
}
