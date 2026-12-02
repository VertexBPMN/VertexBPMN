using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VertexBPMN.Application.Import;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Engine.Execution;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.Acceptance;

[Collection(nameof(N8nConditionExecutionCollection))]
public sealed class N8nImportedBranchTests
{
	[Theory]
	[InlineData("and", true, true, "pass")]
	[InlineData("and", true, false, "fail")]
	[InlineData("or", false, true, "pass")]
	[InlineData("or", false, false, "fail")]
	public async Task ImportedPredicateRoutesToExactlyOneHttpTask(string combinator, bool left, bool right, string expected)
	{
		var ct = TestContext.Current.CancellationToken;
		var workflow = """
			{"name":"branch","nodes":[
			{"name":"start","type":"n8n-nodes-base.webhook"},
			{"name":"check","type":"n8n-nodes-base.if","typeVersion":2.2,"parameters":{"conditions":{
			"combinator":"COMBINE","conditions":[
			{"leftValue":"={{ $json.left }}","rightValue":true,"operator":{"type":"boolean","operation":"equals"}},
			{"leftValue":"={{ $json['data'].right }}","rightValue":true,"operator":{"type":"boolean","operation":"equals"}}]}}},
			{"name":"pass","type":"n8n-nodes-base.httpRequest","parameters":{"url":"https://example.test/pass"}},
			{"name":"fail","type":"n8n-nodes-base.httpRequest","parameters":{"url":"https://example.test/fail"}}],
			"connections":{"start":{"main":[[{"node":"check"}]]},"check":{"main":[[{"node":"pass"}],[{"node":"fail"}]]}}}
			""".Replace("COMBINE", combinator, StringComparison.Ordinal);
		var imported = new N8nWorkflowImporter().Import(workflow);
		Assert.Equal(N8nImportDisposition.NeedsReview, imported.Report.Single(r => r.NodeName == "start").Disposition);
		Assert.All(imported.Report.Where(r => r.NodeName != "start"), r => Assert.Equal(N8nImportDisposition.Migrated, r.Disposition));

		await using var connection = new SqliteConnection("Data Source=:memory:");
		await connection.OpenAsync(ct);
		await using var db = new BpmnDbContext(new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite(connection).Options);
		await db.Database.EnsureCreatedAsync(ct);
		var definition = new ProcessDefinition
		{
			Id = Guid.NewGuid(),
			Name = "branch",
			Key = "n8n_branch",
			Version = 1,
			TenantId = "test",
			TenantScope = "test",
			Deployment = new EngineDeployment { Id = Guid.NewGuid(), Name = "branch" },
			BpmnXml = imported.BpmnXml
		};
		db.ProcessDefinitions.Add(definition);
		await db.SaveChangesAsync(ct);
		var handler = new Mock<IServiceTaskHandler>();
		var resolved = handler.Object;
		var registry = new Mock<IServiceTaskRegistry>();
		registry.Setup(r => r.TryResolve("vertex:connector", out resolved)).Returns(true);
		var runtime = new PersistentProcessExecutionRuntime(db, registry.Object, Mock.Of<IDecisionService>(),
			NullLogger<PersistentProcessExecutionRuntime>.Instance);
		var variables = new Dictionary<string, object>(StringComparer.Ordinal)
		{
			["globalThis"] = "process variable",
			["left"] = left,
			["data"] = JsonSerializer.SerializeToElement(new { right })
		};
		var instance = await runtime.StartAsync(definition, variables, null, "test", cancellationToken: ct);
		Assert.Equal(ProcessInstanceStatus.Completed, instance.Status);
		handler.Verify(h => h.ExecuteAsync(It.Is<IDictionary<string, string>>(a => a["vertex:connector.endpoint"] == "https://example.test/" + expected),
			It.IsAny<IDictionary<string, object>>(), ct), Times.Once);
		handler.VerifyNoOtherCalls();
	}
}
