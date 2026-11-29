using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using VertexBPMN.Api.ML;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Persistence.Services;

namespace VertexBPMN.Tests.Unit.Api;

public sealed class HistoricalPredictiveAnalyticsServiceTests
{
	[Fact(Timeout = 30_000)]
	public async Task PredictDuration_UsesCompletedHistoricalInstancesForCurrentTenant()
	{
		await using var db = await CreateContextAsync();
		db.Events.AddRange(
			Event("tenant-a", "instance-1", "ProcessStarted", DateTimeOffset.Parse("2026-01-01T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
				"""{"processDefinitionKey":"invoice","variables":{"amount":100}}"""),
			Event("tenant-a", "instance-1", "ProcessEnded", DateTimeOffset.Parse("2026-01-01T08:10:00Z", System.Globalization.CultureInfo.InvariantCulture),
				"""{"processDefinitionKey":"invoice"}"""),
			Event("tenant-a", "instance-2", "ProcessStarted", DateTimeOffset.Parse("2026-01-02T09:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
				"""{"processDefinitionKey":"invoice","variables":{"amount":200,"priority":"high"}}"""),
			Event("tenant-a", "instance-2", "ProcessEnded", DateTimeOffset.Parse("2026-01-02T09:30:00Z", System.Globalization.CultureInfo.InvariantCulture),
				"""{"processDefinitionKey":"invoice"}"""),
			Event("tenant-b", "instance-3", "ProcessStarted", DateTimeOffset.Parse("2026-01-03T09:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
				"""{"processDefinitionKey":"invoice"}"""),
			Event("tenant-b", "instance-3", "ProcessEnded", DateTimeOffset.Parse("2026-01-03T10:30:00Z", System.Globalization.CultureInfo.InvariantCulture),
				"""{"processDefinitionKey":"invoice"}"""));
		await db.SaveChangesAsync(TestContext.Current.CancellationToken);

		var service = CreateService(db, "tenant-a");
		var prediction = await service.PredictProcessDurationAsync(
			"invoice",
			new Dictionary<string, object>(StringComparer.Ordinal) { ["amount"] = 50 });

		Assert.Equal("invoice", prediction.ProcessDefinitionKey);
		Assert.InRange(prediction.EstimatedDurationMinutes, 0.1f, 60f);
		Assert.InRange(prediction.ConfidenceScore, 0.1f, 0.95f);
		Assert.Contains("2 completed historical instances", prediction.InfluencingFactors, StringComparer.Ordinal);
	}

	[Fact(Timeout = 30_000)]
	public async Task PredictDuration_TrainsRegressionForThreeSamples()
	{
		await using var db = await CreateContextAsync();
		var started = DateTimeOffset.UtcNow.AddHours(-2);
		for (var index = 1; index <= 3; index++)
		{
			var variables = Enumerable.Range(1, index).ToDictionary(
				number => $"variable-{number}", number => (object)number, StringComparer.Ordinal);
			var payload = System.Text.Json.JsonSerializer.Serialize(new { processDefinitionKey = "invoice", variables });
			db.Events.AddRange(
				Event("tenant-a", $"regression-{index}", "ProcessStarted", started, payload),
				Event("tenant-a", $"regression-{index}", "ProcessEnded", started.AddMinutes(index * 10), payload));
		}
		await db.SaveChangesAsync(TestContext.Current.CancellationToken);

		var prediction = await CreateService(db, "tenant-a").PredictProcessDurationAsync(
			"invoice", new Dictionary<string, object>(StringComparer.Ordinal) { ["amount"] = 50, ["priority"] = "high" });

		Assert.True(float.IsFinite(prediction.EstimatedDurationMinutes));
		Assert.True(prediction.EstimatedDurationMinutes > 0);
		Assert.InRange(prediction.ConfidenceScore, 0.1f, 0.95f);
		Assert.Contains("3 completed historical instances", prediction.InfluencingFactors, StringComparer.Ordinal);
		Assert.True(prediction.MinDuration <= prediction.EstimatedDurationMinutes);
		Assert.True(prediction.MaxDuration >= prediction.EstimatedDurationMinutes);
	}

	[Fact]
	public async Task ExportTrainingData_IsTenantIsolatedAndContainsModelFeatures()
	{
		await using var db = await CreateContextAsync();
		db.Events.AddRange(
			Event("tenant-a", "instance-1", "ProcessStarted", DateTimeOffset.Parse("2026-01-01T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
				"""{"processDefinitionKey":"invoice","variables":{"amount":100}}"""),
			Event("tenant-a", "instance-1", "ProcessEnded", DateTimeOffset.Parse("2026-01-01T08:10:00Z", System.Globalization.CultureInfo.InvariantCulture),
				"""{"processDefinitionKey":"invoice"}"""),
			Event("TENANT-A", "instance-2", "ProcessStarted", DateTimeOffset.Parse("2026-01-01T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
				"""{"processDefinitionKey":"invoice"}"""),
			Event("TENANT-A", "instance-2", "ProcessEnded", DateTimeOffset.Parse("2026-01-01T08:20:00Z", System.Globalization.CultureInfo.InvariantCulture),
				"""{"processDefinitionKey":"invoice"}"""));
		await db.SaveChangesAsync(TestContext.Current.CancellationToken);

		var csv = await CreateService(db, "tenant-a").ExportTrainingDataAsync("invoice");

		Assert.Contains("tenantId,processDefinitionKey,processInstanceId", csv, StringComparison.Ordinal);
		Assert.Contains("\"tenant-a\"", csv, StringComparison.Ordinal);
		Assert.DoesNotContain("\"TENANT-A\"", csv, StringComparison.Ordinal);
		Assert.Contains(",10,", csv, StringComparison.Ordinal);
	}

	[Fact]
	public async Task RequestedTenantOutsideClaim_IsRejected()
	{
		await using var db = await CreateContextAsync();
		var service = CreateService(db, "tenant-a");

		await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
			service.ExportTrainingDataAsync(tenantId: "tenant-b"));
	}

	[Fact]
	public async Task MissingTenantClaim_IsRejectedBeforeReadingGlobalHistory()
	{
		await using var db = await CreateContextAsync();
		var service = CreateService(db, null);
		await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ExportTrainingDataAsync());
	}

	[Fact(Timeout = 30_000)]
	public async Task PredictCompletion_UsesChronologicalTenantEventsOnSqlite()
	{
		await using var db = await CreateContextAsync();
		var instance = Guid.NewGuid();
		var started = new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.FromHours(2));
		const string Payload = """{"processDefinitionKey":"invoice"}""";
		db.Events.AddRange(
			Event("tenant-a", instance.ToString(), "ProcessStarted", started.AddMinutes(5).ToUniversalTime(), Payload),
			Event("tenant-a", instance.ToString(), "ProcessEnded", started.AddMinutes(10), Payload),
			Event("tenant-a", instance.ToString(), "ProcessStarted", started, Payload),
			Event("tenant-a", "other", "ProcessStarted", started, Payload),
			Event("tenant-a", "other", "ProcessEnded", started.AddMinutes(30), Payload),
			Event("TENANT-A", instance.ToString(), "ProcessStarted", started.AddDays(-1), Payload));
		await db.SaveChangesAsync(TestContext.Current.CancellationToken);

		var prediction = await CreateService(db, "tenant-a").PredictProcessCompletionAsync(instance);

		Assert.Equal(1f, prediction.CompletionProbability);
		Assert.Equal(started.AddMinutes(20).UtcDateTime, prediction.EstimatedCompletionTime);
	}

	private static HistoricalPredictiveAnalyticsService CreateService(
		ProcessMiningEventDbContext db,
		string? tenantId)
	{
		var httpContextAccessor = new HttpContextAccessor
		{
			HttpContext = new DefaultHttpContext
			{
				User = new ClaimsPrincipal(new ClaimsIdentity(
					tenantId is null ? [] : [new Claim("tenant_id", tenantId)],
					"Test"))
			}
		};

		return new HistoricalPredictiveAnalyticsService(
			db,
			httpContextAccessor,
			NullLogger<HistoricalPredictiveAnalyticsService>.Instance);
	}

	private static ProcessMiningEvent Event(
		string tenantId,
		string instanceId,
		string eventType,
		DateTimeOffset timestamp,
		string payload) =>
		new()
		{
			EventType = eventType,
			ProcessInstanceId = instanceId,
			TenantId = tenantId,
			Timestamp = timestamp,
			PayloadJson = payload
		};

	private static async Task<ProcessMiningEventDbContext> CreateContextAsync()
	{
		var options = new DbContextOptionsBuilder<ProcessMiningEventDbContext>()
			.UseSqlite("Data Source=:memory:")
			.Options;
		var db = new CaseInsensitiveMiningContext(options);
		try
		{
			await db.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
			await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
			return db;
		}
		catch
		{
			await db.DisposeAsync();
			throw;
		}
	}

	private sealed class CaseInsensitiveMiningContext(DbContextOptions<ProcessMiningEventDbContext> options)
		: ProcessMiningEventDbContext(options)
	{
		protected override void OnModelCreating(ModelBuilder modelBuilder)
		{
			base.OnModelCreating(modelBuilder);
			modelBuilder.Entity<ProcessMiningEvent>().Property(evt => evt.TenantId).UseCollation("NOCASE");
		}
	}
}
