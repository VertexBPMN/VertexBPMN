using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VertexBPMN.Api.Debug;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Integration.Api;

public sealed class PersistentVisualDebugStepApiTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
	private readonly CustomWebApplicationFactory _factory = factory;

	[Fact]
	public async Task CanceledOwnerAndWaiterPreserveTheGateForQueuedAndNewSteps()
	{
		var instanceId = await SeedProcessAsync();
		var independentId = await SeedProcessAsync();
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		deadline.CancelAfter(TimeSpan.FromSeconds(30));
		using var ownerCancellation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
		using var waiterCancellation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
		await using var firstScope = _factory.Services.CreateAsyncScope();
		await using var secondScope = _factory.Services.CreateAsyncScope();
		await using var callerScope = _factory.Services.CreateAsyncScope();
		var caller = callerScope.ServiceProvider.GetRequiredService<IVisualDebugStepService>();
		var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var first = CreatePausedService(firstScope, firstEntered, resume.Task).StepAsync(instanceId, ownerCancellation.Token);
		try
		{
			await firstEntered.Task.WaitAsync(deadline.Token);
			var second = CreatePausedService(secondScope, secondEntered, resume.Task).StepAsync(instanceId, deadline.Token);
			var canceled = caller.StepAsync(instanceId, waiterCancellation.Token);
			await waiterCancellation.CancelAsync();
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
			Assert.False(secondEntered.Task.IsCompleted);
			Assert.True(PersistentVisualDebugStepService.HasInstanceLock(instanceId));

			var independent = await caller.StepAsync(independentId, deadline.Token);
			Assert.Equal("approvalTask", independent.EndActivityId);
			Assert.False(PersistentVisualDebugStepService.HasInstanceLock(independentId));
			await ownerCancellation.CancelAsync();
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
			await secondEntered.Task.WaitAsync(deadline.Token);
			Assert.True(PersistentVisualDebugStepService.HasInstanceLock(instanceId));

			var last = caller.StepAsync(instanceId, deadline.Token);
			Assert.False(last.IsCompleted);
			resume.SetResult();
			Assert.Equal("approvalTask", (await second).EndActivityId);
			Assert.True((await last).ProcessCompleted);
			Assert.False(PersistentVisualDebugStepService.HasInstanceLock(instanceId));
		}
		finally
		{
			resume.TrySetResult();
		}
	}

	[Fact]
	public async Task MissingInstancesDoNotRetainLocksAfterManyDifferentSteps()
	{
		await _factory.InitializeAsync();
		await using var scope = _factory.Services.CreateAsyncScope();
		var service = scope.ServiceProvider.GetRequiredService<IVisualDebugStepService>();
		var inspected = Enumerable.Range(0, 2048).Select(_ => Guid.NewGuid()).ToArray();
		foreach (var id in inspected)
		{
			await Assert.ThrowsAsync<KeyNotFoundException>(() => service.StepAsync(id, TestContext.Current.CancellationToken));
		}
		Assert.DoesNotContain(inspected, PersistentVisualDebugStepService.HasInstanceLock);
	}

	private static PersistentVisualDebugStepService CreatePausedService(AsyncServiceScope scope, TaskCompletionSource entered, Task resume)
	{
		var parser = scope.ServiceProvider.GetRequiredService<IBpmnParser>();
		var paused = new Mock<IBpmnParser>();
		paused.Setup(p => p.ParseAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.Returns<string, CancellationToken>(async (xml, token) =>
			{
				entered.SetResult();
				await resume.WaitAsync(token);
				return await parser.ParseAsync(xml, token);
			});
		return new PersistentVisualDebugStepService(scope.ServiceProvider.GetRequiredService<BpmnDbContext>(), paused.Object,
			NullLogger<PersistentVisualDebugStepService>.Instance);
	}

	[Fact]
	public async Task StepOperationPersistsTokenAndInstanceStateAcrossRequests()
	{
		var processInstanceId = await SeedProcessAsync();
		using var client = _factory.CreateClient();

		var first = await client.PostAsync($"/api/visual-debugger/instance/{processInstanceId}/step", null, TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.OK, first.StatusCode);
		var firstBody = await first.Content.ReadFromJsonAsync<StepResponse>(cancellationToken: TestContext.Current.CancellationToken);
		Assert.NotNull(firstBody);
		Assert.Equal("startEvent", firstBody.StartActivityId);
		Assert.Equal("approvalTask", firstBody.EndActivityId);
		Assert.False(firstBody.ProcessCompleted);

		await using (var scope = _factory.Services.CreateAsyncScope())
		{
			var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
			var instance = await db.ProcessInstances.SingleAsync(value => value.Id == processInstanceId, cancellationToken: TestContext.Current.CancellationToken);
			var token = await db.ExecutionTokens.SingleAsync(value => value.ProcessInstanceId == processInstanceId, cancellationToken: TestContext.Current.CancellationToken);
			Assert.Equal("approvalTask", instance.State);
			Assert.Equal("approvalTask", token.CurrentNodeId);
			Assert.Equal("Active", token.State);
			Assert.Contains(await db.HistoryEvents.Where(value => value.ProcessInstanceId == processInstanceId).ToListAsync(cancellationToken: TestContext.Current.CancellationToken),
				value => value.EventType == "VISUAL_DEBUG_STEP_OVER" && value.ElementId == "approvalTask");
		}

		var second = await client.PostAsync($"/api/visual-debugger/instance/{processInstanceId}/step", null, TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.OK, second.StatusCode);
		var secondBody = await second.Content.ReadFromJsonAsync<StepResponse>(cancellationToken: TestContext.Current.CancellationToken);
		Assert.NotNull(secondBody);
		Assert.Equal("approvalTask", secondBody.StartActivityId);
		Assert.Equal("endEvent", secondBody.EndActivityId);
		Assert.True(secondBody.ProcessCompleted);

		await using (var scope = _factory.Services.CreateAsyncScope())
		{
			var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
			var instance = await db.ProcessInstances.SingleAsync(value => value.Id == processInstanceId, cancellationToken: TestContext.Current.CancellationToken);
			var token = await db.ExecutionTokens.SingleAsync(value => value.ProcessInstanceId == processInstanceId, cancellationToken: TestContext.Current.CancellationToken);
			Assert.Equal(ProcessInstanceStatus.Completed, instance.Status);
			Assert.Equal("Completed", token.State);
			Assert.Empty(instance.ActiveTokens);
		}
	}

	[Fact]
	public async Task ProcessVisualizationReadsPersistedDefinitionTokensAndHistory()
	{
		var processInstanceId = await SeedProcessAsync();
		using var client = _factory.CreateClient();

		var initial = await client.GetAsync($"/api/visual-debug/visualize/{processInstanceId}", TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
		var initialBody = await initial.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: TestContext.Current.CancellationToken);
		Assert.Contains("approvalTask", initialBody.GetProperty("bpmnXml").GetString(), StringComparison.Ordinal);
		Assert.Equal("startEvent", initialBody.GetProperty("activeTokens")[0].GetProperty("activityId").GetString());
		Assert.Empty(initialBody.GetProperty("completedActivities").EnumerateArray());
		Assert.Equal(3, initialBody.GetProperty("metrics").GetProperty("totalActivities").GetInt32());

		var firstStep = await client.PostAsync($"/api/visual-debugger/instance/{processInstanceId}/step", null, TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.OK, firstStep.StatusCode);

		var afterFirstStep = await client.GetFromJsonAsync<JsonElement>($"/api/visual-debug/visualize/{processInstanceId}", cancellationToken: TestContext.Current.CancellationToken);
		Assert.Equal("approvalTask", afterFirstStep.GetProperty("activeTokens")[0].GetProperty("activityId").GetString());
		Assert.Contains(afterFirstStep.GetProperty("completedActivities").EnumerateArray(), value =>
			value.GetProperty("activityId").GetString() == "startEvent");
		Assert.Equal(1, afterFirstStep.GetProperty("metrics").GetProperty("completedActivities").GetInt32());
		Assert.Equal(1, afterFirstStep.GetProperty("metrics").GetProperty("activeActivities").GetInt32());

		var secondStep = await client.PostAsync($"/api/visual-debugger/instance/{processInstanceId}/step", null, TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.OK, secondStep.StatusCode);

		var completed = await client.GetFromJsonAsync<JsonElement>($"/api/visual-debug/visualize/{processInstanceId}", cancellationToken: TestContext.Current.CancellationToken);
		Assert.Empty(completed.GetProperty("activeTokens").EnumerateArray());
		Assert.Contains(completed.GetProperty("completedActivities").EnumerateArray(), value =>
			value.GetProperty("activityId").GetString() == "approvalTask");
		Assert.Equal(3, completed.GetProperty("metrics").GetProperty("completedActivities").GetInt32());
		Assert.Equal(0, completed.GetProperty("metrics").GetProperty("activeActivities").GetInt32());
	}

	[Fact]
	public async Task ProcessVisualizationEnforcesTenantIsolation()
	{
		var processInstanceId = await SeedProcessAsync("tenant-a");
		using var client = _factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-User", "tenant-reader");
		client.DefaultRequestHeaders.Add("X-Test-Tenant", "tenant-b");

		var response = await client.GetAsync($"/api/visual-debug/visualize/{processInstanceId}", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
	}

	[Fact]
	public async Task StepOperationEnforcesTenantIsolation()
	{
		var processInstanceId = await SeedProcessAsync("tenant-a");
		using var client = _factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-User", "tenant-reader");
		client.DefaultRequestHeaders.Add("X-Test-Tenant", "tenant-b");

		var response = await client.PostAsync($"/api/visual-debugger/instance/{processInstanceId}/step", null, TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
	}

	private async Task<Guid> SeedProcessAsync(string? tenantId = null)
	{
		await _factory.InitializeAsync();
		await using var scope = _factory.Services.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
		var deployment = new EngineDeployment
		{
			Id = Guid.NewGuid(),
			Name = $"PersistentStepDeployment-{Guid.NewGuid():N}",
			CreatedAt = DateTime.UtcNow,
			TenantId = tenantId
		};
		var definition = new ProcessDefinition
		{
			Id = Guid.NewGuid(),
			Key = $"PersistentStepProcess-{Guid.NewGuid():N}",
			Name = "Persistent Step Process",
			Version = 1,
			TenantId = tenantId,
			DeploymentId = deployment.Id,
			TenantScope = string.IsNullOrWhiteSpace(tenantId) ? "$global" : tenantId,
			CreatedAt = DateTime.UtcNow,
			BpmnXml = PersistentStepProcessXml
		};
		var instance = new ProcessInstance
		{
			Id = Guid.NewGuid(),
			ProcessDefinitionId = definition.Id,
			TenantId = tenantId,
			State = "Running",
			ProcessId = definition.Key,
			InstanceId = Guid.NewGuid().ToString("N"),
			Status = ProcessInstanceStatus.Running,
			StartedAt = DateTime.UtcNow,
			CreatedAt = DateTime.UtcNow,
			LastModified = DateTime.UtcNow,
			Variables = new Dictionary<string, object>(StringComparer.Ordinal)
		};
		var token = new ExecutionToken
		{
			Id = Guid.NewGuid(),
			ProcessInstanceId = instance.Id,
			CurrentNodeId = "startEvent",
			NodeType = "startEvent",
			State = "Active",
			CreatedAt = DateTime.UtcNow,
			Variables = new Dictionary<string, object>(StringComparer.Ordinal)
		};

		db.EngineDeployments.Add(deployment);
		db.ProcessDefinitions.Add(definition);
		db.ProcessInstances.Add(instance);
		db.ExecutionTokens.Add(token);
		await db.SaveChangesAsync();
		return instance.Id;
	}

	private const string PersistentStepProcessXml = """
                <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL">
                  <process id="persistent-step-process">
                    <startEvent id="startEvent" />
                    <task id="approvalTask" name="Approval" />
                    <endEvent id="endEvent" />
                    <sequenceFlow id="flow-start" sourceRef="startEvent" targetRef="approvalTask" />
                    <sequenceFlow id="flow-end" sourceRef="approvalTask" targetRef="endEvent" />
                  </process>
                </definitions>
                """;


	private sealed record StepResponse(
		Guid ProcessInstanceId,
		Guid TokenId,
		string StartActivityId,
		string EndActivityId,
		string EndNodeType,
		bool ProcessCompleted,
		DateTime Timestamp,
		ProcessInstance Instance);
}
