using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using VertexBPMN.Application;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Examples.EmbeddedWorkflow;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.Modeling;

public sealed class EmbeddedWorkflowTests
{
	[Fact]
	public async Task ExampleEntryPointRunsToCompletion() => Assert.Equal(0, await VertexBPMN.Examples.EmbeddedWorkflow.Program.Main(["--once"]));

	private const string Timer = """
		<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:embedded">
		 <process id="embedded-clock" isExecutable="true"><startEvent id="s"/>
		 <intermediateCatchEvent id="timer"><timerEventDefinition><timeDuration>PT0S</timeDuration></timerEventDefinition></intermediateCatchEvent>
		 <endEvent id="e"/><sequenceFlow id="a" sourceRef="s" targetRef="timer"/><sequenceFlow id="b" sourceRef="timer" targetRef="e"/></process></definitions>
		""";

	[Fact]
	public async Task EmbedsPersistentEngineAndCompletesWorkInProcess()
	{
		var directory = Directory.CreateTempSubdirectory("VertexBPMN-Embedded-Test-");
		var token = TestContext.Current.CancellationToken;
		try
		{
			await using var app = EmbeddedWorkflowHost.Build([], directory);
			await EmbeddedWorkflowHost.InitializeAsync(app.Services, token);
			await app.StartAsync(token);
			try
			{
				Assert.Contains(app.Services.GetServices<IHostedService>(), s => s is JobExecutorService);
				var review = await EmbeddedWorkflowHost.RunExampleAsync(app.Services, token);
				Assert.Equal(ProcessInstanceStatus.Completed, review.Status);
				await using var scope = app.Services.CreateAsyncScope();
				var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
				Assert.True(db.Database.IsSqlite());
				Assert.Equal(3, await db.HistoryEvents.CountAsync(e => e.ProcessInstanceId == review.Id && e.EventType == "NODE_VISITED", token));
				var repository = scope.ServiceProvider.GetRequiredService<IRepositoryService>();
				var definition = await repository.DeployAsync(Timer, "Zeitgeber", "embedded-example", token);
				var runtime = scope.ServiceProvider.GetRequiredService<IRuntimeService>();
				var timer = await runtime.StartProcessByIdAsync(definition.Id, tenantId: "embedded-example", cancellationToken: token);
				using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
				deadline.CancelAfter(TimeSpan.FromSeconds(35));
				while (!await db.ProcessInstances.AsNoTracking().AnyAsync(i => i.Id == timer.Id && i.Status == ProcessInstanceStatus.Completed, deadline.Token))
				{
					await Task.Delay(150, deadline.Token);
				}
				Assert.True(await db.HistoryEvents.AnyAsync(e => e.ProcessInstanceId == timer.Id && e.EventType == "TIMER_FIRED", token));
			}
			finally
			{
				await app.StopAsync(token);
			}
		}
		finally
		{
			directory.Delete(recursive: true);
		}
	}
}
