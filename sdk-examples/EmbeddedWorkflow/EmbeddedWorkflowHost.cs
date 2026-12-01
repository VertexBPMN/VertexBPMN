using Microsoft.EntityFrameworkCore;
using VertexBPMN.Application;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Engine;
using VertexBPMN.Infrastructure;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Infrastructure.Persistence.Services;

namespace VertexBPMN.Examples.EmbeddedWorkflow;

internal static class EmbeddedWorkflowHost
{
	private const string Workflow = """
		<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:embedded">
		 <process id="embedded-review" isExecutable="true">
		  <startEvent id="start"/><userTask id="review" name="Freigeben"/><endEvent id="done"/>
		  <sequenceFlow id="submit" sourceRef="start" targetRef="review"/><sequenceFlow id="finish" sourceRef="review" targetRef="done"/>
		 </process>
		</definitions>
		""";

	internal static WebApplication Build(string[] args, DirectoryInfo directory)
	{
		var builder = WebApplication.CreateBuilder(args);
		builder.WebHost.ConfigureKestrel(options => options.Listen(System.Net.IPAddress.Loopback, 0));
		var configuration = builder.Configuration;
		configuration["OperationalMode"] = "Development";
		configuration["Runtime:Outbox:Enabled"] = "false";
		configuration["DependencyRegistry:Provider"] = "Sqlite";
		foreach (var context in new[] { "Bpmn", "Tenants", "Simulation", "ProcessMiningEvents", "Decision", "DependencyRegistry" })
		{
			var key = context == "DependencyRegistry" ? context : context + "_Development";
			configuration[$"ConnectionStrings:{key}"] = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
			{
				DataSource = Path.Combine(directory.FullName, context + ".db"),
				Pooling = false
			}.ToString();
		}
		builder.Services.AddAllEngineDbContexts(configuration);
		builder.Services.AddRuntimePersistenceServices(configuration);
		builder.Services.AddApplicationServices(configuration);
		builder.Services.AddEngineServices(configuration);
		var app = builder.Build();
		app.MapGet("/", () => "VertexBPMN – eingebettete Engine");
		return app;
	}

	internal static async Task InitializeAsync(IServiceProvider services, CancellationToken token)
	{
		await using var scope = services.CreateAsyncScope();
		foreach (var type in new[] { typeof(BpmnDbContext), typeof(TenantDbContext), typeof(SimulationScenarioDbContext),
			typeof(ProcessMiningEventDbContext), typeof(DecisionDbContext), typeof(DependencyRegistryDbContext) })
		{
			var db = (DbContext)scope.ServiceProvider.GetRequiredService(type);
			await db.Database.EnsureCreatedAsync(token);
		}
	}

	internal static async Task<ProcessInstance> RunExampleAsync(IServiceProvider services, CancellationToken token)
	{
		await using var scope = services.CreateAsyncScope();
		var repository = scope.ServiceProvider.GetRequiredService<IRepositoryService>();
		var runtime = scope.ServiceProvider.GetRequiredService<IRuntimeService>();
		var tasks = scope.ServiceProvider.GetRequiredService<ITaskService>();
		const string tenant = "embedded-example";
		var definition = await repository.DeployAsync(Workflow, "Freigabe", tenant, token);
		var instance = await runtime.StartProcessByIdAsync(definition.Id, tenantId: tenant, cancellationToken: token);
		var task = await tasks.ListAsync(instance.Id, tenantId: tenant, cancellationToken: token).SingleAsync(token);
		await tasks.CompleteAsync(task.Id, cancellationToken: token);
		return await runtime.GetByIdAsync(instance.Id, token) ?? throw new InvalidOperationException("Prozessinstanz fehlt.");
	}
}
