using System.Xml.Linq;
using VertexBPMN.Domain.Model.Bpmn;
using VertexBPMN.Engine.Parsing;

namespace VertexBPMN.Tests.Parsing;

public sealed class BpmnCallableDocumentTests
{
	[Theory]
	[InlineData("B.1.0.bpmn", "WFP-6-2", "global-task", "task")]
	[InlineData("B.2.0.bpmn", "WFP-6-1", "_d4afdad7-65a5-40c6-9fee-e13ba4c0bed4", "userTask")]
	[InlineData("C.5.0.bpmn", "_3d1ef204-2d4c-4643-8fc5-c319cc032ec0", "_774bc005-0917-43d5-ab70-0f9fe123fbd1", "process")]
	public async Task MiwgCallerResolvesTheDeclaredTarget(string file, string callerId, string targetId, string expectedType)
	{
		var path = Path.Combine(AppContext.BaseDirectory, "TestData", "Reference", file);
		var token = TestContext.Current.CancellationToken;
		var xml = await File.ReadAllTextAsync(path, token);
		var doc = new BpmnCallableDocument(await new BpmnParser().ParseAsync(xml, token));
		var caller = doc.SelectProcess(callerId);
		var call = Assert.Single(caller.Tasks!, task => task.Type == "callActivity"
			&& task.Attributes?.GetValueOrDefault("calledElement") == targetId);
		Assert.True(doc.TryResolve(doc.GetReference(call), out var child, out var globalTask));

		if (expectedType == "process")
		{
			Assert.Null(globalTask);
			Assert.Equal(targetId, child!.ProcessId);
			const string childStart = "_d8214574-bb4c-42ff-aabb-398eb95b2f2a";
			Assert.Contains(child.Events!, e => e.Id == childStart && e.Type == "startEvent");
			Assert.DoesNotContain(caller.Events!, e => e.Id == childStart);
			Assert.NotEmpty(child.Tasks!);
			Assert.All(child.Tasks!, task => Assert.Equal(targetId, task.ProcessId));
		}
		else
		{
			Assert.Null(child);
			Assert.Equal(targetId, globalTask!.Id);
			Assert.Equal(expectedType, globalTask.Type);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task QualifiedCallsSelectOnlyDeclaredTargetsInTheMatchingNamespace(bool streaming)
	{
		const string xml = """
			<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:t="urn:here" targetNamespace="urn:here">
			  <process id="parent">
			    <startEvent id="pStart"/>
			    <callActivity id="local" calledElement="t:child"/>
			    <callActivity xmlns:t="urn:elsewhere" id="foreign" calledElement="t:child"/>
			    <callActivity id="unbound" calledElement="unbound:child"/>
			  </process>
			  <process id="child" name="Child">
			    <startEvent id="cStart"/><task id="job"/><exclusiveGateway id="choice"/><subProcess id="nested"/>
			    <sequenceFlow id="path" sourceRef="cStart" targetRef="job"/>
			  </process>
			  <globalTask id="check"/>
			  <foreign:globalUserTask xmlns:foreign="urn:other" id="extension"/>
			</definitions>
			""";
		var parser = new BpmnParser(new BpmnParserOptions { EnableStreamingParse = streaming, StreamingThreshold = 1 });
		var aggregate = await parser.ParseAsync(xml, TestContext.Current.CancellationToken);
		var doc = new BpmnCallableDocument(aggregate);
		Assert.Equal("parent", aggregate.ProcessId);
		Assert.Equal(2, aggregate.Events!.Count);
		var parent = doc.SelectProcess("parent");
		var calls = parent.Tasks!.ToDictionary(t => t.Id, StringComparer.Ordinal);

		Assert.True(doc.TryResolve(doc.GetReference(calls["local"]), out var child, out var global));
		Assert.Null(global);
		Assert.Same(doc.SelectProcess("child"), child);
		Assert.Equal("Child", child!.Name);
		Assert.Equal("cStart", Assert.Single(child.Events!).Id);
		Assert.Equal("job", Assert.Single(child.Tasks!).Id);
		Assert.Equal("choice", Assert.Single(child.Gateways!).Id);
		Assert.Equal("nested", Assert.Single(child.Subprocesses!).Id);
		Assert.Equal("path", Assert.Single(child.SequenceFlows!).Id);
		Assert.Equal("pStart", Assert.Single(parent.Events!).Id);

		Assert.False(doc.TryResolve(doc.GetReference(calls["foreign"]), out _, out _));
		Assert.Throws<InvalidOperationException>(() => doc.GetReference(calls["unbound"]));
		Assert.Throws<InvalidOperationException>(() => doc.SelectProcess("Child"));
		Assert.False(doc.TryResolve("extension", out _, out _));
		Assert.False(doc.TryResolve("nested", out _, out _));
		Assert.True(doc.TryResolve(XName.Get("check", "urn:here"), out _, out var task));
		Assert.Equal("task", task!.Type);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task GlobalOnlyDocumentPreservesUserTaskExecutionAttributes(bool streaming)
	{
		const string xml = """
			<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:camunda="http://camunda.org/schema/1.0/bpmn" targetNamespace="urn:library">
			  <globalUserTask id="review" name="Review" implementation="##WebService" camunda:assignee="reviewer"/>
			</definitions>
			""";
		var parser = new BpmnParser(new BpmnParserOptions { EnableStreamingParse = streaming, StreamingThreshold = 1 });
		var doc = new BpmnCallableDocument(await parser.ParseAsync(xml, TestContext.Current.CancellationToken));

		Assert.True(doc.TryResolve(XName.Get("review", "urn:library"), out var process, out var global));
		Assert.Null(process);
		Assert.Equal("Review", global!.Name);
		Assert.Equal("userTask", global.Type);
		Assert.Equal("##WebService", global.Implementation);
		Assert.Equal("reviewer", global.Attributes!["camunda:assignee"]);
		Assert.Throws<InvalidOperationException>(() => doc.SelectProcess("review"));
	}

	[Fact]
	public async Task GlobalTaskRespectsTheConfiguredAttributeRedaction()
	{
		const string xml = """
			<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:camunda="http://camunda.org/schema/1.0/bpmn">
			  <globalUserTask id="review" camunda:assignee="reviewer" camunda:priority="50"/>
			</definitions>
			""";
		var parser = new BpmnParser(new BpmnParserOptions
		{
			RedactionPolicies = new BpmnRedactionPolicies { StripConfidentialData = true, RedactedAttributes = new(StringComparer.Ordinal) { "assignee" } }
		});
		var doc = new BpmnCallableDocument(await parser.ParseAsync(xml, TestContext.Current.CancellationToken));

		Assert.True(doc.TryResolve("review", out _, out var task));
		Assert.DoesNotContain("camunda:assignee", task!.Attributes!.Keys, StringComparer.Ordinal);
		Assert.Equal("50", task.Attributes["camunda:priority"]);
	}

	[Fact]
	public async Task SelectingAProcessPreservesTheOriginalStrictDocumentAndCachedAggregate()
	{
		const string xml = """
			<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:strict">
			  <!-- preserve this XML comment and spacing -->
			  <process id="main"><task id="one"/></process><process id="second"><task id="two"/></process>
			</definitions>
			""";
		var parser = new BpmnParser(new BpmnParserOptions { CacheSize = 2, RoundtripMode = BpmnRoundtripMode.Strict });
		var aggregate = await parser.ParseAsync(xml, TestContext.Current.CancellationToken);
		var selected = new BpmnCallableDocument(aggregate).SelectProcess("second");
		Assert.Equal("two", Assert.Single(selected.Tasks!).Id);
		Assert.Equal(xml, selected.RawMetadata!.OriginalXml);
		var cached = await parser.ParseAsync(xml, TestContext.Current.CancellationToken);
		Assert.Equal("main", cached.ProcessId);
		Assert.Equal(2, cached.Tasks!.Count);
		Assert.Equal(xml, cached.RawMetadata!.OriginalXml);
	}
}
