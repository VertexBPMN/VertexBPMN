using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.Modeling;

public sealed partial class ModelingTransportTests
{
	[Theory]
	[InlineData("terminate-instance")]
	[InlineData("terminate-scope")]
	public async Task CancelledTimerNeverAppearsAsCompleted(string action)
	{
		const string process = """
			<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:progress">
			 <process id="interrupt-progress" isExecutable="true"><startEvent id="begin"/><subProcess id="scope">
			  <startEvent id="inner"/><parallelGateway id="fork"/><userTask id="trigger"/>
			  <intermediateCatchEvent id="timer"><timerEventDefinition><timeDuration>P1D</timeDuration></timerEventDefinition></intermediateCatchEvent>
			  <endEvent id="interrupt"><terminateEventDefinition/></endEvent><endEvent id="normal"/>
			  <sequenceFlow id="a" sourceRef="inner" targetRef="fork"/><sequenceFlow id="b" sourceRef="fork" targetRef="timer"/>
			  <sequenceFlow id="c" sourceRef="fork" targetRef="trigger"/><sequenceFlow id="d" sourceRef="trigger" targetRef="interrupt"/>
			  <sequenceFlow id="f" sourceRef="timer" targetRef="normal"/></subProcess><userTask id="after"/><endEvent id="end"/>
			  <sequenceFlow id="g" sourceRef="begin" targetRef="scope"/><sequenceFlow id="h" sourceRef="scope" targetRef="after"/>
			  <sequenceFlow id="i" sourceRef="after" targetRef="end"/></process></definitions>
			""";
		const string tenant = "modeling-a";
		await using var scope = host.CreateScope();
		var services = scope.ServiceProvider;
		var definition = await services.GetRequiredService<IRepositoryService>().DeployAsync(process, "Unterbrechung", tenant, Token);
		var instance = await services.GetRequiredService<IRuntimeService>().StartProcessByIdAsync(definition.Id, tenantId: tenant, cancellationToken: Token);
		Assert.Contains("timer", instance.ActiveTokens, StringComparer.Ordinal);
		if (action == "terminate-instance")
		{
			await services.GetRequiredService<IProcessExecutionRuntime>().TerminateAsync(instance.Id, tenant, Token);
		}
		else
		{
			var tasks = services.GetRequiredService<ITaskService>();
			var trigger = await tasks.ListAsync(instance.Id, tenantId: tenant, cancellationToken: Token).SingleAsync(t => t.ActivityId == "trigger", Token);
			await tasks.CompleteAsync(trigger.Id, cancellationToken: Token);
		}
		using var request = new HttpRequestMessage(HttpMethod.Get, $"api/inspector/process-instance/{instance.Id:D}/state");
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.Token("ReadOnly", tenant));
		using var response = await host.Backend.SendAsync(request, Token);
		response.EnsureSuccessStatusCode();
		using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
		var states = document.RootElement.GetProperty("nodeStates");
		Assert.Equal("Cancelled", states.GetProperty("timer").GetString());
		Assert.Equal("Open", states.GetProperty("normal").GetString());
		Assert.Equal(action == "terminate-instance" ? "Open" : "Active", states.GetProperty("after").GetString());
	}

	private const string ParallelProcess = """
		<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:inspector">
		 <process id="node-progress" isExecutable="true"><startEvent id="s"/><parallelGateway id="fork"/>
		 <userTask id="a"/><userTask id="b"/><parallelGateway id="join"/><exclusiveGateway id="choice" default="finish"/>
		 <userTask id="unused"/><endEvent id="e"/>
		 <sequenceFlow id="start" sourceRef="s" targetRef="fork"/><sequenceFlow id="left" sourceRef="fork" targetRef="a"/>
		 <sequenceFlow id="right" sourceRef="fork" targetRef="b"/><sequenceFlow id="aj" sourceRef="a" targetRef="join"/>
		 <sequenceFlow id="bj" sourceRef="b" targetRef="join"/><sequenceFlow id="pick" sourceRef="join" targetRef="choice"/>
		 <sequenceFlow id="optional" sourceRef="choice" targetRef="unused"><conditionExpression>extra == true</conditionExpression></sequenceFlow>
		 <sequenceFlow id="finish" sourceRef="choice" targetRef="e"/><sequenceFlow id="unused-end" sourceRef="unused" targetRef="e"/>
		 </process></definitions>
		""";

	[Fact]
	public async Task InspectorReportsOneStatePerNodeAcrossBothParallelBranches()
	{
		await using var scope = host.CreateScope();
		var services = scope.ServiceProvider;
		var repository = services.GetRequiredService<IRepositoryService>();
		var runtime = services.GetRequiredService<IRuntimeService>();
		var tasks = services.GetRequiredService<ITaskService>();
		const string tenant = "modeling-a";
		var definition = await repository.DeployAsync(ParallelProcess, "Fortschritt", tenant, Token);
		var instance = await runtime.StartProcessByIdAsync(definition.Id, new Dictionary<string, object>(StringComparer.Ordinal) { ["extra"] = false }, tenantId: tenant, cancellationToken: Token);
		var pending = await tasks.ListAsync(instance.Id, tenantId: tenant, cancellationToken: Token).ToListAsync(Token);
		Assert.Equal(2, pending.Count);
		await CheckProgress("Active", "Active", "Open", "Open", "Open");
		await tasks.CompleteAsync(pending.Single(t => t.ActivityId == "a").Id, cancellationToken: Token);
		await CheckProgress("Completed", "Active", "Active", "Open", "Open");
		await tasks.CompleteAsync(pending.Single(t => t.ActivityId == "b").Id, cancellationToken: Token);
		await CheckProgress("Completed", "Completed", "Completed", "Completed", "Completed");
		using var forbidden = await Inspect("different");
		Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

		var db = services.GetRequiredService<BpmnDbContext>();
		Assert.Equal(7, await db.HistoryEvents.CountAsync(e => e.ProcessInstanceId == instance.Id && e.EventType == "NODE_VISITED", Token));
		await db.HistoryEvents.Where(e => e.ProcessInstanceId == instance.Id && e.EventType == "NODE_VISITED").ExecuteDeleteAsync(Token);
		await db.HistoryEvents.Where(e => e.ProcessInstanceId == instance.Id && e.EventType == "PROCESS_STARTED").ExecuteUpdateAsync(set => set.SetProperty(e => e.Data, "{}"), Token);
		using var legacy = await Inspect(tenant);
		using var previous = JsonDocument.Parse(await legacy.Content.ReadAsStringAsync(Token));
		Assert.Equal("Unknown", previous.RootElement.GetProperty("nodeStates").GetProperty("unused").GetString());
		Assert.Equal("Completed", previous.RootElement.GetProperty("nodeStates").GetProperty("a").GetString());

		var stopped = await runtime.StartProcessByIdAsync(definition.Id, new Dictionary<string, object>(StringComparer.Ordinal) { ["extra"] = false }, tenantId: tenant, cancellationToken: Token);
		await services.GetRequiredService<IProcessExecutionRuntime>().TerminateAsync(stopped.Id, tenant, Token);
		var stoppedInstance = await db.ProcessInstances.AsNoTracking().SingleAsync(i => i.Id == stopped.Id, Token);
		var stoppedStates = await VertexBPMN.Engine.Execution.InstanceNodeProgress.ReadAsync(db, stoppedInstance, definition.BpmnXml, [], Token);
		Assert.Equal(("Cancelled", "Cancelled", "Open"), (stoppedStates["a"], stoppedStates["b"], stoppedStates["e"]));

		async Task CheckProgress(string a, string b, string join, string choice, string end)
		{
			using var response = await Inspect(tenant);
			response.EnsureSuccessStatusCode();
			using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
			Assert.Equal(definition.BpmnXml, document.RootElement.GetProperty("bpmnXml").GetString());
			var states = document.RootElement.GetProperty("nodeStates").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString(), StringComparer.Ordinal);
			Assert.Equal(8, states.Count);
			Assert.Equal(("Completed", "Completed", a, b, join, choice, "Open", end),
				(states["s"], states["fork"], states["a"], states["b"], states["join"], states["choice"], states["unused"], states["e"]));
		}

		async Task<HttpResponseMessage> Inspect(string tenantId)
		{
			using var request = new HttpRequestMessage(HttpMethod.Get, $"api/inspector/process-instance/{instance.Id:D}/state");
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.Token("ReadOnly", tenantId));
			return await host.Backend.SendAsync(request, Token);
		}
	}
}
