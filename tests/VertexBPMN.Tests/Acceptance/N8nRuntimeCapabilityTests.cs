using System.Xml.Linq;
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

public sealed class N8nRuntimeCapabilityTests : IAsyncLifetime
{
	private const string Tenant = "n8n-runtime";
	private readonly SqliteConnection _connection = new("Data Source=:memory:");
	private readonly BpmnDbContext _db;
	private readonly PersistentProcessExecutionRuntime _runtime;

	public N8nRuntimeCapabilityTests()
	{
		_db = new BpmnDbContext(new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite(_connection).Options);
		_runtime = new PersistentProcessExecutionRuntime(_db, Mock.Of<IServiceTaskRegistry>(),
			Mock.Of<IDecisionService>(), NullLogger<PersistentProcessExecutionRuntime>.Instance);
	}

	public async ValueTask InitializeAsync()
	{
		await _connection.OpenAsync(TestContext.Current.CancellationToken);
		await _db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
	}

	public async ValueTask DisposeAsync()
	{
		await _db.DisposeAsync();
		await _connection.DisposeAsync();
	}

	[Theory]
	[InlineData("timeDuration", "PT0S")]
	[InlineData("timeCycle", "PT0S")]
	[InlineData("timeCycle", "R/PT0S")]
	[InlineData("timeCycle", "R3/PT0S")]
	public async Task CatchTimerRunsOnce(string element, string value)
	{
		var ct = TestContext.Current.CancellationToken;
		var definition = await StoreAsync(WithActivity(TimerCatch(element, value)), ct);
		var instance = await _runtime.StartAsync(definition, null, null, Tenant, cancellationToken: ct);
		Assert.Equal(ProcessInstanceStatus.Running, instance.Status);
		var job = await _db.Jobs.SingleAsync(ct);
		Assert.True(await _runtime.ExecuteJobAsync(job.Id, "test", ct));
		Assert.False(await _runtime.ExecuteJobAsync(job.Id, "test", ct));
		Assert.Equal(ProcessInstanceStatus.Completed, (await _db.ProcessInstances.AsNoTracking().SingleAsync(ct)).Status);
		Assert.Equal(1, await _db.Jobs.CountAsync(ct));
	}

	[Theory]
	[InlineData("PT3M", 180)]
	[InlineData("PT2H", 7200)]
	[InlineData("P1D", 86400)]
	public async Task PositiveDurationWaitsUntilItsConfiguredDueDate(string duration, int seconds)
	{
		var ct = TestContext.Current.CancellationToken;
		var definition = await StoreAsync(WithActivity(TimerCatch("timeDuration", duration)), ct);
		var before = DateTime.UtcNow;
		await _runtime.StartAsync(definition, null, null, Tenant, cancellationToken: ct);
		var job = await _db.Jobs.SingleAsync(ct);
		Assert.InRange(job.DueDate, before.AddSeconds(seconds), DateTime.UtcNow.AddSeconds(seconds));
		Assert.False(await _runtime.ExecuteJobAsync(job.Id, "test", ct));
	}

	[Fact]
	public async Task CronCatchIsRejected()
	{
		var ct = TestContext.Current.CancellationToken;
		var definition = await StoreAsync(WithActivity(TimerCatch("timeCycle", "0 9 * * *")), ct);
		var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
			await _runtime.StartAsync(definition, null, null, Tenant, cancellationToken: ct));
		Assert.Contains("no supported due date", error.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task TimerStartDoesNotRegisterARecurringJob()
	{
		var ct = TestContext.Current.CancellationToken;
		var definition = await StoreAsync("""
			<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL"><process id="scheduled">
			<startEvent id="s"><timerEventDefinition><timeCycle>R/PT1H</timeCycle></timerEventDefinition></startEvent>
			<sequenceFlow id="f" sourceRef="s" targetRef="end"/><endEvent id="end"/></process></definitions>
			""", ct);
		var instance = await _runtime.StartAsync(definition, null, null, Tenant, cancellationToken: ct);
		Assert.Equal(ProcessInstanceStatus.Completed, instance.Status);
		Assert.False(await _db.Jobs.AnyAsync(ct));
	}

	[Fact]
	public async Task CallActivityResolvesImportedDefinitionByTenantAndKey()
	{
		var ct = TestContext.Current.CancellationToken;
		var child = new N8nWorkflowImporter().Import("""
			{"name":"child","nodes":[{"name":"begin","type":"n8n-nodes-base.webhook"}]}
			""");
		var definition = await StoreAsync(child.BpmnXml, ct);
		var parent = await StoreAsync(WithActivity($"<callActivity id='node' calledElement='{definition.Key}'/>"), ct);
		var instance = await _runtime.StartAsync(parent, null, null, Tenant, cancellationToken: ct);
		Assert.Equal(ProcessInstanceStatus.Completed, instance.Status);
		Assert.True(await _db.ProcessInstances.AnyAsync(i => i.ProcessDefinitionId == definition.Id &&
			i.TenantId == Tenant && i.Status == ProcessInstanceStatus.Completed, ct));
	}

	private static string TimerCatch(string element, string value) =>
		$"<intermediateCatchEvent id='node'><timerEventDefinition><{element}>{value}</{element}></timerEventDefinition></intermediateCatchEvent>";

	private static string WithActivity(string activity) => $"""
		<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL"><process id="parent">
		<startEvent id="s"/><sequenceFlow id="a" sourceRef="s" targetRef="node"/>{activity}
		<sequenceFlow id="b" sourceRef="node" targetRef="end"/><endEvent id="end"/></process></definitions>
		""";

	private async Task<ProcessDefinition> StoreAsync(string xml, CancellationToken ct)
	{
		XNamespace bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
		var key = (string)XDocument.Parse(xml).Descendants(bpmn + "process").Single().Attribute("id")!;
		var definition = new ProcessDefinition
		{
			Id = Guid.NewGuid(),
			Key = key,
			Name = key,
			Version = 1,
			TenantId = Tenant,
			TenantScope = Tenant,
			Deployment = new EngineDeployment { Id = Guid.NewGuid(), Name = key },
			BpmnXml = xml
		};
		_db.ProcessDefinitions.Add(definition);
		await _db.SaveChangesAsync(ct);
		return definition;
	}
}
