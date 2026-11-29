using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenTelemetry.Trace;
using VertexBPMN.Application;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Engine.Execution;
using VertexBPMN.Engine.Parsing;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Infrastructure.Persistence.InMemory;
using VertexBPMN.Infrastructure.Stores;

namespace VertexBPMN.Tests.Integration.Engine;

public sealed class DistributedCallActivityTests
{
	private readonly BpmnParser _parser = new();
	private readonly InMemoryProcessInstanceStore _store = new();
	private readonly Mock<IMessageDispatcher> _dispatcher = new();
	private readonly ServiceTaskRegistry _registry = new();

	private const string ParentWithLocalChild = """
			<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:t="urn:calls" targetNamespace="urn:calls">
			  <globalTask id="check" />
			  <process id="parent">
			    <startEvent id="pStart"/><callActivity id="callChild" calledElement="t:child"/>
			    <serviceTask id="publish" implementation="after-child"/><endEvent id="pEnd"/>
			    <sequenceFlow id="p1" sourceRef="pStart" targetRef="callChild"/>
			    <sequenceFlow id="p2" sourceRef="callChild" targetRef="publish"/>
			    <sequenceFlow id="p3" sourceRef="publish" targetRef="pEnd"/>
			  </process>
			  <process id="child">
			    <startEvent id="cStart"/><callActivity id="callCheck" calledElement="t:check"/>
			    <serviceTask id="compute" implementation="inside-child"/><endEvent id="cEnd"/>
			    <sequenceFlow id="c1" sourceRef="cStart" targetRef="callCheck"/>
			    <sequenceFlow id="c2" sourceRef="callCheck" targetRef="compute"/>
			    <sequenceFlow id="c3" sourceRef="compute" targetRef="cEnd"/>
			  </process>
			</definitions>
			""";

	[Fact]
	public async Task LocalChildRunsItsOwnProcessAndReturnsToItsCallerAfterTheGlobalTask()
	{
		var ct = TestContext.Current.CancellationToken;
		var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var handler = new Mock<IServiceTaskHandler>();
		handler.Setup(h => h.ExecuteAsync(It.IsAny<IDictionary<string, string>>(), It.IsAny<IDictionary<string, object>>(), ct))
			.Returns(() => { entered.SetResult(); return completed.Task; });
		_registry.Register("inside-child", handler.Object);
		using var engine = CreateEngine();
		var foreignToken = new ExecutionToken(Guid.NewGuid(), Guid.NewGuid(), "publish", "serviceTask");
		await _store.SaveTokenAsync(foreignToken);
		var execution = engine.ExecuteAsync(await _parser.ParseAsync(ParentWithLocalChild, ct), ct);
		try
		{
			await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
			Assert.DoesNotContain(_dispatcher.Invocations, invocation => invocation.Method.Name == nameof(IMessageDispatcher.DispatchServiceTaskAsync));
		}
		finally
		{
			completed.TrySetResult();
		}
		await execution;

		var parent = Assert.Single(_dispatcher.Invocations, invocation => invocation.Method.Name == nameof(IMessageDispatcher.DispatchServiceTaskAsync));
		Assert.Equal("after-child", parent.Arguments[1]);
		var childToken = Assert.Single(PublishedTokens(), token => token.CurrentNodeId == "compute");
		Assert.NotEqual(Assert.IsType<Guid>(parent.Arguments[4]), childToken.ProcessInstanceId);
		var pending = Assert.Single(await _store.GetPendingTokensAsync());
		Assert.Equal(foreignToken.Id, pending.Id);
	}

	[Fact]
	public async Task RegisteredDocumentRunsItsChildAgainstPersistedSQLiteInstances()
	{
		var ct = TestContext.Current.CancellationToken;
		await using var connection = new SqliteConnection("Data Source=:memory:");
		await connection.OpenAsync(ct);
		var options = new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite(connection).Options;
		_registry.Register("inside-child", Mock.Of<IServiceTaskHandler>());
		await using (var db = new BpmnDbContext(options))
		{
			await db.Database.EnsureCreatedAsync(ct);
			using var engine = CreateEngine(new ProductionProcessInstanceStore(db));
			await engine.RegisterBpmnModelAsync("parent", """
				<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:calls">
				  <process id="parent"><startEvent id="oldStart"/></process>
				</definitions>
				""", ct);
			await engine.RegisterBpmnModelAsync("parent", ParentWithLocalChild, ct);
			await engine.ExecuteProcessAsync("parent", ct);
		}

		await using var read = new BpmnDbContext(options);
		var instances = await read.ProcessInstances.AsNoTracking().ToListAsync(ct);
		var parent = Assert.Single(instances, instance => instance.ProcessId == "parent");
		var child = Assert.Single(instances, instance => instance.ProcessId == "child");
		Assert.Equal(parent.Id, child.ParentProcessInstanceId);
		Assert.Equal("callChild", child.CallingActivityId);
		Assert.Equal(parent.ProcessDefinitionId, child.ProcessDefinitionId);
		var versions = await read.ProcessDefinitions.OrderBy(definition => definition.Version).ToListAsync(ct);
		Assert.Collection(versions, first => Assert.Equal(1, first.Version), second =>
		{
			Assert.Equal(2, second.Version);
			Assert.Equal(second.Id, parent.ProcessDefinitionId);
		});
		Assert.Equal(ProcessInstanceStatus.Completed, child.Status);
		Assert.Equal(ProcessInstanceStatus.Completed, parent.Status);
	}

	[Fact]
	public async Task RemoteDispatchAcknowledgementKeepsTheChildAndCallerWaiting()
	{
		var ct = TestContext.Current.CancellationToken;
		using var engine = CreateEngine();
		await engine.ExecuteAsync(await _parser.ParseAsync(ParentWithLocalChild, ct), ct);

		var dispatch = Assert.Single(_dispatcher.Invocations, invocation => invocation.Method.Name == nameof(IMessageDispatcher.DispatchServiceTaskAsync));
		Assert.Equal("inside-child", dispatch.Arguments[1]);
		foreach (var nodeId in new[] { "compute", "callChild" })
		{
			var token = Assert.Single(PublishedTokens(), value => value.CurrentNodeId == nodeId);
			Assert.Equal(ExecutionToken.WaitingState, (await _store.GetTokenAsync(token.Id)).State);
		}
	}

	[Theory]
	[InlineData("auditor")]
	[InlineData(null)]
	public async Task CalledGlobalUserTaskDispatchesOnceAndKeepsTheCallerWaiting(string? assignee)
	{
		var assignment = assignee is null ? string.Empty : $"""camunda:assignee="{assignee}" """;
		var xml = $"""
			<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:camunda="http://camunda.org/schema/1.0/bpmn" targetNamespace="urn:calls">
			  <globalUserTask id="review" {assignment}/>
			  <process id="parent">
			    <startEvent id="start"/><callActivity id="requestReview" calledElement="review"/>
			    <serviceTask id="send" implementation="after-review"/>
			    <sequenceFlow id="p1" sourceRef="start" targetRef="requestReview"/>
			    <sequenceFlow id="p2" sourceRef="requestReview" targetRef="send"/>
			  </process>
			</definitions>
			""";
		var ct = TestContext.Current.CancellationToken;
		using var engine = CreateEngine();
		await engine.ExecuteAsync(await _parser.ParseAsync(xml, ct), ct);

		var delivery = Assert.Single(_dispatcher.Invocations, invocation => invocation.Method.Name
			is nameof(IMessageDispatcher.DispatchUserTaskAsync) or nameof(IMessageDispatcher.QueueTaskAsync));
		if (assignee is null)
		{
			Assert.Equal(nameof(IMessageDispatcher.QueueTaskAsync), delivery.Method.Name);
			Assert.Equal("review", delivery.Arguments[0]);
			Assert.Equal("userTask", delivery.Arguments[1]);
		}
		else
		{
			Assert.Equal(nameof(IMessageDispatcher.DispatchUserTaskAsync), delivery.Method.Name);
			Assert.Equal(assignee, delivery.Arguments[0]);
			Assert.Equal("review", delivery.Arguments[1]);
		}
		Assert.DoesNotContain(_dispatcher.Invocations, invocation => invocation.Method.Name == nameof(IMessageDispatcher.DispatchServiceTaskAsync));
		var caller = Assert.Single(PublishedTokens(), token => token.CurrentNodeId == "requestReview");
		Assert.Equal(ExecutionToken.WaitingState, (await _store.GetTokenAsync(caller.Id)).State);
	}

	[Fact]
	public async Task MessageCompletingTheChildContinuesTheCallerExactlyOnce()
	{
		const string xml = """
			<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:calls">
			  <message id="approval" name="approval"/>
			  <process id="parent">
			    <startEvent id="pStart"/><callActivity id="delegate" calledElement="child"/>
			    <serviceTask id="publish" implementation="after-approval"/><endEvent id="pEnd"/>
			    <sequenceFlow id="p1" sourceRef="pStart" targetRef="delegate"/>
			    <sequenceFlow id="p2" sourceRef="delegate" targetRef="publish"/>
			    <sequenceFlow id="p3" sourceRef="publish" targetRef="pEnd"/>
			  </process>
			  <process id="child">
			    <startEvent id="cStart"/><intermediateCatchEvent id="awaitApproval"><messageEventDefinition messageRef="approval"/></intermediateCatchEvent><endEvent id="cEnd"/>
			    <sequenceFlow id="c1" sourceRef="cStart" targetRef="awaitApproval"/>
			    <sequenceFlow id="c2" sourceRef="awaitApproval" targetRef="cEnd"/>
			  </process>
			</definitions>
			""";
		var ct = TestContext.Current.CancellationToken;
		using var engine = CreateEngine();
		await engine.ExecuteAsync(await _parser.ParseAsync(xml, ct), ct);
		Assert.DoesNotContain(_dispatcher.Invocations, invocation => invocation.Method.Name == nameof(IMessageDispatcher.DispatchServiceTaskAsync));
		var subscription = Assert.Single(_dispatcher.Invocations, invocation => invocation.Method.Name == nameof(IMessageDispatcher.SubscribeToMessageAsync));
		var resume = Assert.IsType<Func<Message, Task>>(subscription.Arguments[1]);
		var approval = new Message("approval", string.Empty, new Dictionary<string, object>(StringComparer.Ordinal));
		await resume(approval);
		await resume(approval);

		var service = Assert.Single(_dispatcher.Invocations, invocation => invocation.Method.Name == nameof(IMessageDispatcher.DispatchServiceTaskAsync));
		Assert.Equal("after-approval", service.Arguments[1]);
	}

	private IEnumerable<ExecutionToken> PublishedTokens() => _dispatcher.Invocations
		.Where(invocation => invocation.Method.Name == nameof(IMessageDispatcher.PublishTokenAsync))
		.Select(invocation => Assert.IsType<ExecutionToken>(invocation.Arguments[0]));

	private DistributedProcessEngine CreateEngine(IProcessInstanceStore? store = null) =>
		new(NullLogger<DistributedProcessEngine>.Instance, _registry, _dispatcher.Object, store ?? _store,
			Mock.Of<IDmnEngine>(), Mock.Of<IDmnParser>(), Mock.Of<ICmmnParser>(), _parser, Mock.Of<IAiDecisionService>(), TracerProvider.Default);
}
