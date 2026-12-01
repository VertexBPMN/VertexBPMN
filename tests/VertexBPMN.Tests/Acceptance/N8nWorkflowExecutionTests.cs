using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VertexBPMN.Application.Connectors;
using VertexBPMN.Application.Import;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Domain.Model.Bpmn;
using VertexBPMN.Engine.Execution;
using VertexBPMN.Engine.Parsing;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.Acceptance;

public sealed class N8nWorkflowExecutionTests
{
	[Theory]
	[InlineData("webhook-http-if", 20, "/audit,/pass")]
	[InlineData("webhook-http-if", 0, "/audit,/fail")]
	[InlineData("schedule-http-switch", 22, "/audit,/high")]
	[InlineData("schedule-http-switch", 14, "/audit,/medium")]
	[InlineData("schedule-http-switch", 4, "/audit,/low")]
	[InlineData("manual-wait-http", 0, "/resumed")]
	public async Task ImportedWorkflowSendsExpectedRequestsAndCompletes(string fixture, int amount, string paths)
	{
		var ct = TestContext.Current.CancellationToken;
		var requests = new ConcurrentQueue<string>();
		var builder = WebApplication.CreateSlimBuilder();
		builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
		await using var stub = builder.Build();
		stub.MapPost("/{name}", (HttpContext http) =>
		{
			requests.Enqueue(http.Request.Path.Value!);
			return Results.Json(new { ok = true });
		});
		await stub.StartAsync(ct);
		var source = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "TestData", "Fixtures", "n8n", fixture + ".json"), ct);
		var imported = new N8nWorkflowImporter().Import(source.Replace("http://example.test", stub.Urls.Single(), StringComparison.Ordinal));
		var model = await new BpmnParser().ParseAsync(imported.BpmnXml, ct);
		Assert.DoesNotContain(BpmnDeploymentValidator.Validate(model), d => d.Severity == ValidationSeverity.Error);
		Assert.All(imported.Report.Where(r => r.NodeName != "start"), r => Assert.Equal(N8nImportDisposition.Migrated, r.Disposition));

		await using var connection = new SqliteConnection("Data Source=:memory:");
		await connection.OpenAsync(ct);
		await using var db = new BpmnDbContext(new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite(connection).Options);
		await db.Database.EnsureCreatedAsync(ct);
		var definition = new ProcessDefinition
		{
			Id = Guid.NewGuid(),
			Key = model.ProcessId,
			Name = fixture,
			Version = 1,
			TenantId = "test",
			TenantScope = "test",
			Deployment = new EngineDeployment { Id = Guid.NewGuid(), Name = fixture },
			BpmnXml = imported.BpmnXml
		};
		db.ProcessDefinitions.Add(definition);
		await db.SaveChangesAsync(ct);
		using var transport = new HttpClientHandler { AllowAutoRedirect = false, CheckCertificateRevocationList = true };
		using var client = new HttpClient(transport);
		await using var services = new ServiceCollection().BuildServiceProvider();
		var runtime = new PersistentProcessExecutionRuntime(db, Registry(client, services), Mock.Of<IDecisionService>(), NullLogger<PersistentProcessExecutionRuntime>.Instance);
		var instance = await runtime.StartAsync(definition, new Dictionary<string, object>(StringComparer.Ordinal) { ["amount"] = amount }, null, "test", cancellationToken: ct);
		if (fixture == "manual-wait-http")
		{
			Assert.Equal(ProcessInstanceStatus.Running, instance.Status);
			Assert.Empty(requests);
			Assert.True(await runtime.ExecuteJobAsync((await db.Jobs.SingleAsync(ct)).Id, "test", ct));
		}
		Assert.Equal(ProcessInstanceStatus.Completed, (await db.ProcessInstances.AsNoTracking().SingleAsync(ct)).Status);
		Assert.Equal(paths.Split(','), requests.ToArray());
	}

	private static IServiceTaskRegistry Registry(HttpClient client, IServiceProvider services)
	{
		var redaction = new ConnectorRedactionPolicy();
		var executor = new HttpConnectorExecutor(client, new HttpDataResponseReader(64 * 1024, redaction));
		var connectors = new ConnectorRuntime(new ConnectorRegistry([executor]), new ConnectorRateLimitPolicy(), redaction, NullLogger<ConnectorRuntime>.Instance);
		IServiceTaskHandler? handler = new VertexConnectorServiceTaskHandler(connectors, services.GetRequiredService<IServiceScopeFactory>(), new ConfigurationBuilder().Build());
		var registry = new Mock<IServiceTaskRegistry>();
		registry.Setup(r => r.TryResolve("vertex:connector", out handler)).Returns(true);
		return registry.Object;
	}
}
