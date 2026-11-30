using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenTelemetry.Trace;
using VertexBPMN.Application;
using VertexBPMN.Application.Messaging;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Domain.Model.Bpmn;
using VertexBPMN.Engine.Execution;
using VertexBPMN.Engine.Parsing;
using VertexBPMN.Infrastructure.Persistence.InMemory;

namespace VertexBPMN.Tests.Integration.Engine;

[Collection("ProcessMemoryMeasurements")]
public sealed class DistributedCallSubscriptionLifetimeTests
{
	private const string ParentAndChild = """
		<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:calls">
		  <message id="approval" name="approval"/>
		  <process id="parent">
		    <startEvent id="parentStart"/><callActivity id="delegate" calledElement="child"/><endEvent id="parentEnd"/>
		    <sequenceFlow id="p1" sourceRef="parentStart" targetRef="delegate"/>
		    <sequenceFlow id="p2" sourceRef="delegate" targetRef="parentEnd"/>
		  </process>
		  <process id="child">
		    <startEvent id="childStart"/>
		    <intermediateCatchEvent id="awaitApproval"><messageEventDefinition messageRef="approval"/></intermediateCatchEvent>
		    <endEvent id="childEnd"/>
		    <sequenceFlow id="c1" sourceRef="childStart" targetRef="awaitApproval"/>
		    <sequenceFlow id="c2" sourceRef="awaitApproval" targetRef="childEnd"/>
		  </process>
		</definitions>
		""";

	[Fact]
	public async Task ReusedDispatcherReleasesCompletedCallTracesAfterChildMessageDelivery()
	{
		var ct = TestContext.Current.CancellationToken;
		var registry = new ServiceTaskRegistry();
		var dispatcher = new InMemoryMessageDispatcher(registry);
		var store = new InMemoryProcessInstanceStore();
		var parser = new BpmnParser();
		var model = await parser.ParseAsync(ParentAndChild, ct);
		using var engine = new DistributedProcessEngine(NullLogger<DistributedProcessEngine>.Instance, registry, dispatcher, store,
			Mock.Of<IDmnEngine>(), Mock.Of<IDmnParser>(), Mock.Of<ICmmnParser>(), parser, Mock.Of<IAiDecisionService>(), TracerProvider.Default);

		for (var run = 0; run < 2; run++)
		{
			var trace = await CompleteCallAsync(engine, model, dispatcher, store, ct);
			await AssertTraceReleasedAsync(trace, ct);
		}
		GC.KeepAlive(dispatcher);
	}

	[Fact]
	public async Task TerminalSchedulerFailureDetachesTheOtherWaitingBranch()
	{
		var ct = TestContext.Current.CancellationToken;
		// This dispatcher deliberately keeps every registered callback, including after the error.
		var dispatcher = new Mock<IMessageDispatcher>();
		var store = new InMemoryProcessInstanceStore();
		var faultingStore = new Mock<IProcessInstanceStore>();
		faultingStore.Setup(s => s.SaveTokenAsync(It.IsAny<ExecutionToken>())).Returns<ExecutionToken>(store.SaveTokenAsync);
		faultingStore.Setup(s => s.GetTokenAsync(It.IsAny<Guid>())).Returns<Guid>(store.GetTokenAsync);
		faultingStore.Setup(s => s.GetTokensForInstanceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
			.Returns<Guid, CancellationToken>(store.GetTokensForInstanceAsync);
		faultingStore.Setup(s => s.GetActiveWorkersAsync()).Returns(store.GetActiveWorkersAsync);
		faultingStore.Setup(s => s.SaveWorkerAsync(It.IsAny<WorkerNode>())).Returns<WorkerNode>(store.SaveWorkerAsync);
		var parser = new BpmnParser();
		using var engine = new DistributedProcessEngine(NullLogger<DistributedProcessEngine>.Instance, new ServiceTaskRegistry(),
			dispatcher.Object, faultingStore.Object, Mock.Of<IDmnEngine>(), Mock.Of<IDmnParser>(), Mock.Of<ICmmnParser>(),
			parser, Mock.Of<IAiDecisionService>(), TracerProvider.Default);
		var trace = await RunUntilSchedulerFailsAsync(engine, dispatcher, faultingStore, parser, ct);
		await AssertTraceReleasedAsync(trace, ct);

		faultingStore.Setup(s => s.GetTokensForInstanceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
			.Returns<Guid, CancellationToken>(store.GetTokensForInstanceAsync);
		faultingStore.Invocations.Clear();
		var late = GetRegisteredCallback(dispatcher, "late");
		await late(new Message("late", string.Empty, new(StringComparer.Ordinal)));
		faultingStore.VerifyNoOtherCalls();
		GC.KeepAlive(dispatcher);
	}

	private static async Task<WeakReference<List<string>>> RunUntilSchedulerFailsAsync(DistributedProcessEngine engine,
		Mock<IMessageDispatcher> dispatcher, Mock<IProcessInstanceStore> store, BpmnParser parser, CancellationToken ct)
	{
		const string parallelWaits = """
			<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:calls">
			  <message id="wake"/><message id="late"/>
			  <process id="parent">
			    <startEvent id="p"/><callActivity id="delegate" calledElement="child"/><endEvent id="parentEnd"/>
			    <sequenceFlow id="p1" sourceRef="p" targetRef="delegate"/><sequenceFlow id="p2" sourceRef="delegate" targetRef="parentEnd"/>
			  </process>
			  <process id="child">
			    <startEvent id="c"/><intermediateCatchEvent id="a"><messageEventDefinition messageRef="wake"/></intermediateCatchEvent>
			    <intermediateCatchEvent id="b"><messageEventDefinition messageRef="late"/></intermediateCatchEvent><endEvent id="end"/>
			    <sequenceFlow id="a1" sourceRef="c" targetRef="a"/><sequenceFlow id="b1" sourceRef="c" targetRef="b"/>
			    <sequenceFlow id="a2" sourceRef="a" targetRef="end"/><sequenceFlow id="b2" sourceRef="b" targetRef="end"/>
			  </process>
			</definitions>
			""";
		var trace = await engine.ExecuteAsync(await parser.ParseAsync(parallelWaits, ct), ct);
		var wake = GetRegisteredCallback(dispatcher, "wake");
		_ = GetRegisteredCallback(dispatcher, "late");
		var failure = new InvalidOperationException("The store cannot enumerate the remaining tokens.");
		store.Setup(s => s.GetTokensForInstanceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ThrowsAsync(failure);
		var error = await Assert.ThrowsAsync<InvalidOperationException>(() => wake(new Message("wake", string.Empty, new(StringComparer.Ordinal))));
		Assert.Same(failure, error);
		return new WeakReference<List<string>>(trace);
	}

	private static Func<Message, Task> GetRegisteredCallback(Mock<IMessageDispatcher> dispatcher, string name)
	{
		var subscription = Assert.Single(dispatcher.Invocations, invocation =>
			invocation.Method.Name == nameof(IMessageDispatcher.SubscribeToMessageAsync) && Equals(invocation.Arguments[0], name));
		return Assert.IsType<Func<Message, Task>>(subscription.Arguments[1]);
	}

	private static async Task AssertTraceReleasedAsync(WeakReference<List<string>> trace, CancellationToken ct)
	{
		for (var attempt = 0; attempt < 3 && IsAliveAfterCollection(trace); attempt++)
		{
			// The publisher may still be unwinding its asynchronous callback.
			await Task.Delay(TimeSpan.FromMilliseconds(25), ct);
		}
		Assert.False(IsAliveAfterCollection(trace), "A dispatcher callback still retains the finished run's trace.");
	}

	private static async Task<WeakReference<List<string>>> CompleteCallAsync(DistributedProcessEngine engine, BpmnModel model,
		InMemoryMessageDispatcher dispatcher, InMemoryProcessInstanceStore store, CancellationToken ct)
	{
		var previousInstances = dispatcher.ExecutionTokens.Select(token => token.ProcessInstanceId).ToHashSet();
		var trace = await engine.ExecuteAsync(model, ct);
		var currentTokens = dispatcher.ExecutionTokens.Where(token => !previousInstances.Contains(token.ProcessInstanceId)).ToArray();
		var parent = Assert.Single(currentTokens, token => token.CurrentNodeId == "delegate");
		var child = Assert.Single(currentTokens, token => token.CurrentNodeId == "awaitApproval");
		Assert.Equal(ExecutionToken.WaitingState, (await store.GetTokenAsync(parent.Id)).State);
		Assert.Equal(ExecutionToken.WaitingState, (await store.GetTokenAsync(child.Id)).State);
		Assert.Equal(parent.ProcessInstanceId, (await store.GetInstanceAsync(child.ProcessInstanceId.ToString())).ParentProcessInstanceId);

		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
		timeout.CancelAfter(TimeSpan.FromSeconds(10));
		await dispatcher.PublishMessageAsync(new Message("approval", string.Empty, new Dictionary<string, object>(StringComparer.Ordinal)), ct);
		while ((await store.GetInstanceAsync(parent.ProcessInstanceId.ToString())).Status != ProcessInstanceStatus.Completed)
		{
			await Task.Delay(TimeSpan.FromMilliseconds(10), timeout.Token);
		}
		Assert.Equal(ProcessInstanceStatus.Completed, (await store.GetInstanceAsync(child.ProcessInstanceId.ToString())).Status);
		Assert.Equal("parentEnd", (await store.GetTokenAsync(parent.Id)).CurrentNodeId);
		Assert.Equal("childEnd", (await store.GetTokenAsync(child.Id)).CurrentNodeId);
		Assert.Contains("CallActivityCompleted: delegate -> child", trace, StringComparer.Ordinal);
		return new WeakReference<List<string>>(trace);
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	[System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "S1215", Justification = "This isolated lifetime regression must collect unreachable traces before querying their weak references.")]
	private static bool IsAliveAfterCollection(WeakReference<List<string>> trace)
	{
		GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
		return trace.TryGetTarget(out _);
	}
}
