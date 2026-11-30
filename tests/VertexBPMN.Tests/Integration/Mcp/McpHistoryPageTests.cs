using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using InstanceHistoryPage = VertexBPMN.Api.Controllers.InstanceHistoryPageController.InstanceHistoryPage;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Sdk;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Integration.Mcp;

public sealed class McpHistoryPageTests
{
	[Fact]
	public async Task HistoryCursorPreservesTiedEventsAndRejectsForeignInstances()
	{
		await using var factory = new CustomWebApplicationFactory();
		using var adminHttp = factory.CreateClient();
		var admin = new VertexBpmnClient(adminHttp);
		var ct = TestContext.Current.CancellationToken;
		const string tenant = "history-reader";
		var key = $"history-{Guid.NewGuid():N}";
		var xml = $"<definitions xmlns='http://www.omg.org/spec/BPMN/20100524/MODEL'><process id='{key}'><startEvent id='s'/><sequenceFlow id='f' sourceRef='s' targetRef='e'/><endEvent id='e'/></process></definitions>";
		Assert.NotNull(await admin.DeployProcessAsync(xml, key, tenant, ct));
		var instance = await admin.StartProcessAsync(key, tenantId: tenant, cancellationToken: ct);
		Assert.NotNull(instance);
		var ids = await InsertTiedEventsAsync(factory, tenant, instance.Id, ct);

		using var reader = factory.CreateClient();
		reader.DefaultRequestHeaders.Add("X-Test-User", "reader");
		reader.DefaultRequestHeaders.Add("X-Test-Tenant", tenant);
		var uri = $"api/history/by-process-instance/{instance.Id:D}/page";
		var first = await reader.GetFromJsonAsync<InstanceHistoryPage>(uri, ct);
		Assert.NotNull(first);
		Assert.Equal(64, first.Events.Count);
		Assert.NotNull(first.NextCursor);
		var second = await reader.GetFromJsonAsync<InstanceHistoryPage>($"{uri}?after={first.NextCursor}", ct);
		Assert.NotNull(second);
		var observed = first.Events.Concat(second.Events).Where(item => item.Type == "TestEvent").Select(item => item.Id).ToList();
		Assert.Equal(ids.Count, observed.Count);
		Assert.True(ids.SetEquals(observed));

		await InsertLateEventAsync(factory, tenant, instance.Id, ct);
		using var changed = await reader.GetAsync($"{uri}?after={first.NextCursor}", ct);
		Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
		var replay = await reader.GetFromJsonAsync<InstanceHistoryPage>(uri, ct);
		Assert.NotNull(replay);
		Assert.Equal("LateCommit", replay.Events[0].Type);

		using var mismatchedCursor = await reader.GetAsync($"{uri}?after={Guid.NewGuid():D}", ct);
		Assert.Equal(HttpStatusCode.BadRequest, mismatchedCursor.StatusCode);
		reader.DefaultRequestHeaders.Remove("X-Test-Tenant");
		reader.DefaultRequestHeaders.Add("X-Test-Tenant", "another-tenant");
		using var foreign = await reader.GetAsync(uri, ct);
		Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
	}

	private static async Task<HashSet<Guid>> InsertTiedEventsAsync(CustomWebApplicationFactory factory, string tenant, Guid instanceId, CancellationToken ct)
	{
		var ids = Enumerable.Range(0, 70).Select(_ => Guid.NewGuid()).ToHashSet();
		await using (var scope = factory.Services.CreateAsyncScope())
		{
			var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
			foreach (var id in ids)
			{
				db.HistoryEvents.Add(new HistoryEvent
				{
					Id = id, TenantId = tenant, ProcessInstanceId = instanceId, EventType = "TestEvent",
					ElementId = "step", Timestamp = DateTime.UnixEpoch
				});
			}
			await db.SaveChangesAsync(ct);
		}

		return ids;
	}

	private static async Task InsertLateEventAsync(CustomWebApplicationFactory factory, string tenant, Guid instanceId, CancellationToken ct)
	{
		await using var scope = factory.Services.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
		db.HistoryEvents.Add(new HistoryEvent
		{
			Id = Guid.NewGuid(), TenantId = tenant, ProcessInstanceId = instanceId, EventType = "LateCommit",
			ElementId = "step", Timestamp = DateTime.UnixEpoch.AddSeconds(-1)
		});
		await db.SaveChangesAsync(ct);
	}
}
