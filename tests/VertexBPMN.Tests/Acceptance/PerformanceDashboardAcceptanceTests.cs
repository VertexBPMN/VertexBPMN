using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VertexBPMN.Api.Services;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Sdk;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Acceptance;

public sealed class PerformanceDashboardAcceptanceTests
{
	private static readonly string[] SupportedTypes = ["serviceTask"];
	[Fact]
	public async Task DashboardTracksPersistedCompletionsAndExpiredWorkers()
	{
		var ct = TestContext.Current.CancellationToken;
		await using var host = new CustomWebApplicationFactory();
		using var client = host.CreateClient();
		var api = new VertexBpmnClient(client);
		var first = await DashboardAsync(client, ct);
		var baseline = first.GetProperty("processMetrics").GetProperty("totalProcesses").GetInt64();
		var completed = first.GetProperty("processMetrics").GetProperty("completedToday").GetInt64();
		const string model = "<definitions xmlns='http://www.omg.org/spec/BPMN/20100524/MODEL'><process id='perf-ended'><startEvent id='s'/><sequenceFlow id='flow' sourceRef='s' targetRef='e'/><endEvent id='e'/></process></definitions>";
		Assert.NotNull(await api.DeployProcessAsync(model, "perf-ended", "perf", ct));
		Assert.NotNull(await api.StartProcessAsync("perf-ended", tenantId: "perf", cancellationToken: ct));
		using var registration = await client.PostAsJsonAsync("/api/load-balancer/workers",
			new { workerId = "perf-worker", hostName = "localhost", port = 8123, maxCapacity = 2, supportedNodeTypes = SupportedTypes }, ct);
		registration.EnsureSuccessStatusCode();
		var live = await DashboardAsync(client, ct);
		Assert.Equal(baseline + 1, live.GetProperty("processMetrics").GetProperty("totalProcesses").GetInt64());
		Assert.Equal(completed + 1, live.GetProperty("processMetrics").GetProperty("completedToday").GetInt64());
		var workers = live.GetProperty("workerMetrics");
		Assert.Contains(workers.GetProperty("workerLoad").EnumerateArray(), w => w.GetProperty("workerId").GetString() == "perf-worker" && w.GetProperty("active").GetBoolean());
		await using var scope = host.Services.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
		var worker = await db.WorkerRegistrations.FindAsync(["perf-worker"], ct);
		Assert.NotNull(worker);
		worker.LastHeartbeat = DateTime.UtcNow.AddMinutes(-3);
		await db.SaveChangesAsync(ct);
		var after = (await DashboardAsync(client, ct)).GetProperty("workerMetrics");
		Assert.Equal(workers.GetProperty("activeWorkers").GetInt64() - 1, after.GetProperty("activeWorkers").GetInt64());
		Assert.Equal(workers.GetProperty("totalWorkers").GetInt64(), after.GetProperty("totalWorkers").GetInt64());
		client.DefaultRequestHeaders.Add("X-Test-User", "tenant-reader");
		using var denied = await client.GetAsync("/api/performance/dashboard", ct);
		Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
	}

	[Fact]
	public async Task MonitoringCanPauseAndResumeActualRequestMeasurements()
	{
		var ct = TestContext.Current.CancellationToken;
		await using var host = new CustomWebApplicationFactory();
		using var client = host.CreateClient();
		var sampler = host.Services.GetRequiredService<PerformanceSampler>();
		using var stop = await client.PostAsync("/api/performance/stop-monitoring", null, ct);
		stop.EnsureSuccessStatusCode();
		sampler.Capture();
		Assert.Empty(sampler.Read(1));
		using var start = await client.PostAsync("/api/performance/start-monitoring", null, ct);
		start.EnsureSuccessStatusCode();
		using var measured = await client.GetAsync("/api/performance/metrics", ct);
		measured.EnsureSuccessStatusCode();
		sampler.Capture();
		var sample = Assert.Single(sampler.Read(1));
		Assert.Equal(1, sample.TotalRequests);
		Assert.True(sample.AvgResponseTime >= 0);
		sampler.Capture();
		Assert.Null(sampler.Read(1)[^1].AvgResponseTime);
		for (var capture = 0; capture <= PerformanceSampler.MaxSamples; capture++)
		{
			sampler.Capture();
		}
		Assert.Equal(PerformanceSampler.MaxSamples, sampler.Read(1).Length);
		using var tooLong = await client.GetAsync("/api/performance/trends?hours=25", ct);
		Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
	}

	[Fact]
	public async Task FailedRuntimeSourceReturnsUnavailable()
	{
		var ct = TestContext.Current.CancellationToken;
		await using var host = new CustomWebApplicationFactory();
		using var client = host.CreateClient();
		await using var scope = host.Services.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
		await db.Database.ExecuteSqlRawAsync("ALTER TABLE WorkerRegistrations RENAME TO UnavailableWorkers", ct);
		using var outage = await client.GetAsync("/api/performance/dashboard", ct);
		Assert.Equal(HttpStatusCode.ServiceUnavailable, outage.StatusCode);
		await db.Database.ExecuteSqlRawAsync("ALTER TABLE UnavailableWorkers RENAME TO WorkerRegistrations", ct);
		Assert.True((await DashboardAsync(client, ct)).TryGetProperty("workerMetrics", out _));
	}

	private static Task<JsonElement> DashboardAsync(HttpClient client, CancellationToken ct) =>
		client.GetFromJsonAsync<JsonElement>("/api/performance/dashboard", ct);
}
