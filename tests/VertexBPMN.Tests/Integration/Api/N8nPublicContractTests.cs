using Microsoft.Extensions.DependencyInjection;
using VertexBPMN.Cli;
using VertexBPMN.Sdk;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Integration.Api;

[Collection("IntegratedApi")]
public sealed class N8nPublicContractTests
{
	private const string Workflow = """{"name":"public","nodes":[{"name":"Start","type":"n8n-nodes-base.manualTrigger"}]}""";

	[Fact]
	public async Task SdkReadsOptionalCodeUsingBothTenantOverloads()
	{
		var ct = TestContext.Current.CancellationToken;
		await using var app = new CustomWebApplicationFactory();
		using var http = app.CreateClient();
		var sdk = new VertexBpmnClient(http, new VertexBpmnClientOptions { TenantId = "default" });
		var implicitTenant = await sdk.ImportN8nWorkflowAsync(Workflow, ct);
		var explicitTenant = await sdk.ImportN8nWorkflowAsync(Workflow, "default", ct);
		Assert.Equal(implicitTenant!.BpmnXml, explicitTenant!.BpmnXml);
		foreach (var result in new[] { implicitTenant, explicitTenant })
		{
			var item = Assert.Single(result.Report);
			Assert.Equal("N8N_MANUAL_START", item.Code);
			Assert.Equal("Start", item.NodeName);
			Assert.Equal("Migrated", item.Disposition);
		}
		var legacy = System.Text.Json.JsonSerializer.Deserialize<N8nImportReportItem>(
			"""{"nodeName":"Start","nodeType":"n8n-nodes-base.manualTrigger","disposition":"Migrated","message":"Start"}""", System.Text.Json.JsonSerializerOptions.Web);
		Assert.Null(legacy!.Code);
	}

	[Fact]
	public async Task CliPreservesExistingLinesAndAddsTheCode()
	{
		var ct = TestContext.Current.CancellationToken;
		await using var app = new CustomWebApplicationFactory().WithTestServices(s => s.AddSingleton<DashboardLauncher>());
		using var http = app.CreateClient();
		await using var scope = app.Services.CreateAsyncScope();
		await using var output = new StringWriter();
		await using var error = new StringWriter();
		var cli = new CliApplication(scope.ServiceProvider, output, error);
		var source = Path.GetTempFileName();
		var bpmn = Path.GetTempFileName();
		try
		{
			await File.WriteAllTextAsync(source, Workflow, ct);
			Assert.Equal(0, await cli.RunAsync(["import-n8n", source, bpmn, "default"], ct));
			var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
			Assert.Equal(["n8n workflow imported: " + bpmn, "Migrated: Start - Mapped to a manual start event.", "  Code: N8N_MANUAL_START"], lines);
			Assert.Contains("startEvent", await File.ReadAllTextAsync(bpmn, ct), StringComparison.Ordinal);
		}
		finally
		{
			File.Delete(source);
			File.Delete(bpmn);
		}
	}
}
