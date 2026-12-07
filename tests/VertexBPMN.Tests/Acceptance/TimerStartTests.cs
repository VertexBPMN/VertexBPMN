using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VertexBPMN.Application;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Engine.Execution;
using VertexBPMN.Engine.Parsing;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Infrastructure.Persistence.Repositories;
using RepositoryService = VertexBPMN.Application.RepositoryService;

namespace VertexBPMN.Tests.Acceptance;

public sealed class TimerStartTests
{
	private const string Monitoring = """
		<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL"><process id="monitor">
		  <startEvent id="daily"><timerEventDefinition><timeCycle>0 6 * * *</timeCycle></timerEventDefinition></startEvent>
		  <sequenceFlow id="a" sourceRef="daily" targetRef="researched"/><endEvent id="researched"/>
		  <startEvent id="weekly"><timerEventDefinition><timeCycle>0 16 * * 5</timeCycle></timerEventDefinition></startEvent>
		  <sequenceFlow id="b" sourceRef="weekly" targetRef="briefed"/><endEvent id="briefed"/>
		</process></definitions>
		""";

	[Fact]
	public async Task DeploymentAndRepeatedPollsStartOnlyTheDuePathAndRetireOlderSchedules()
	{
		var ct = TestContext.Current.CancellationToken;
		await using var connection = new SqliteConnection("Data Source=:memory:");
		await connection.OpenAsync(ct);
		var options = new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite(connection).Options;
		await using var db = new BpmnDbContext(options);
		await db.Database.EnsureCreatedAsync(ct);
		var repo = new RepositoryService(new ProcessDefinitionRepository(db), new BpmnParser(), new ConfigurationBuilder().Build());
		var first = await repo.DeployAsync(Monitoring, "Synthetic monitoring", "demo", ct);
		var other = await repo.DeployAsync(Monitoring, "Other tenant", "other", ct);
		var timers = await db.TimerStartSubscriptions.AsNoTracking().Where(t => t.DefinitionId == first.Id).ToListAsync(ct);
		Assert.Equal(2, timers.Count);
		foreach (var timer in timers)
		{
			for (var poll = 0; poll < 2; poll++)
			{
				await using var worker = new BpmnDbContext(options);
				var runtime = new PersistentProcessExecutionRuntime(worker, Mock.Of<IServiceTaskRegistry>(), Mock.Of<IDecisionService>(),
					NullLogger<PersistentProcessExecutionRuntime>.Instance);
				await runtime.FireStartTimerAsync(first.Id, timer.StartEventId, timer.DueUtcTicks, new DateTime(timer.DueUtcTicks, DateTimeKind.Utc), ct);
			}
			var events = await db.HistoryEvents.AsNoTracking().Where(e => e.TenantId == "demo").ToListAsync(ct);
			var fired = Assert.Single(events, e => e.EventType == "TIMER_START_FIRED" && e.ElementId == timer.StartEventId);
			var visited = events.Where(e => e.ProcessInstanceId == fired.ProcessInstanceId && e.EventType == "NODE_VISITED")
				.OrderBy(e => e.Timestamp).Select(e => e.ElementId);
			Assert.Equal([timer.StartEventId, timer.StartEventId == "daily" ? "researched" : "briefed"], visited, StringComparer.Ordinal);
		}
		Assert.Equal(2, await db.ProcessInstances.CountAsync(i => i.State == "Completed" && i.TenantId == "demo", ct));
		db.ChangeTracker.Clear();
		var replacement = await repo.DeployAsync(Monitoring, "Replacement", "demo", ct);
		Assert.False(await db.TimerStartSubscriptions.AnyAsync(t => t.DefinitionId == first.Id, ct));
		Assert.Equal(2, await db.TimerStartSubscriptions.CountAsync(t => t.DefinitionId == other.Id, ct));
		await repo.DeleteAsync(replacement.Id, ct);
		Assert.False(await db.TimerStartSubscriptions.AnyAsync(t => t.DefinitionId == replacement.Id, ct));
	}

	[Theory]
	[InlineData("daily", 6)]
	[InlineData("weekly", 16)]
	public async Task MigratedSchedulesAreDispatchedByJobExecutorExactlyOnce(string eventId, int hour)
	{
		var ct = TestContext.Current.CancellationToken;
		await using var connection = new SqliteConnection("Data Source=:memory:");
		await connection.OpenAsync(ct);
		var options = new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite(connection).Options;
		await using var db = new BpmnDbContext(options);
		await db.GetService<IMigrator>().MigrateAsync("20261203123000_AiModelRegistryAuditOutbox", ct);
		for (var version = 1; version <= 2; version++)
		{
			db.ProcessDefinitions.Add(new ProcessDefinition
			{
				Id = Guid.NewGuid(), Key = "monitor", Name = "monitor", Version = version, TenantScope = "demo", TenantId = "demo",
				BpmnXml = Monitoring, Deployment = new EngineDeployment { Name = "demo" }, CreatedAt = DateTime.UtcNow
			});
		}
		await db.SaveChangesAsync(ct);
		await db.Database.MigrateAsync(ct);
		var clock = new Mock<TimeProvider>();
		var due = new DateTimeOffset(2026, 12, 11, hour, 0, 0, TimeSpan.Zero);
		clock.Setup(c => c.GetUtcNow()).Returns(due.AddSeconds(-1));
		await using var services = new ServiceCollection().AddLogging()
			.AddScoped(_ => new BpmnDbContext(options)).AddScoped<IJobRepository, JobRepository>()
			.AddSingleton(clock.Object).AddSingleton(Mock.Of<IServiceTaskRegistry>()).AddSingleton(Mock.Of<IDecisionService>())
			.AddScoped<PersistentProcessExecutionRuntime>().AddScoped<ITimerStartDispatcher, TimerStartDispatcher>()
			.BuildServiceProvider();
		using var jobs = new JobExecutorService(services, NullLogger<JobExecutorService>.Instance, Mock.Of<IServiceTaskRegistry>());
		await jobs.RunPollingIterationAsync(ct);
		Assert.Equal(2, await db.TimerStartSubscriptions.CountAsync(ct));
		Assert.False(await db.ProcessInstances.AnyAsync(ct));
		clock.Setup(c => c.GetUtcNow()).Returns(due);
		await jobs.RunPollingIterationAsync(ct);
		await jobs.RunPollingIterationAsync(ct);
		var fired = await db.HistoryEvents.SingleAsync(e => e.EventType == "TIMER_START_FIRED", ct);
		Assert.Equal(eventId, fired.ElementId);
		var instance = await db.ProcessInstances.SingleAsync(ct);
		Assert.Equal("Completed", instance.State);
		Assert.Equal(2, (await db.ProcessDefinitions.SingleAsync(d => d.Id == instance.ProcessDefinitionId, ct)).Version);
	}

	[Fact]
	public async Task RolledBackClaimCanBeRetriedByCompetingWorkersAndFiniteTimerIsConsumed()
	{
		var ct = TestContext.Current.CancellationToken;
		var filename = Path.Combine(Path.GetTempPath(), $"vertex-timer-{Guid.NewGuid():N}.sqlite");
		var options = new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite(
			new SqliteConnectionStringBuilder { DataSource = filename, Pooling = false }.ToString()).Options;
		try
		{
			await using var db = new BpmnDbContext(options);
			await db.Database.EnsureCreatedAsync(ct);
			var repo = new RepositoryService(new ProcessDefinitionRepository(db), new BpmnParser(), new ConfigurationBuilder().Build());
			var xml = Monitoring.Replace("<timeCycle>0 6 * * *</timeCycle>", "<timeCycle>R2/PT12S</timeCycle>", StringComparison.Ordinal);
			var definition = await repo.DeployAsync(xml, "Retry", "demo", ct);
			var timer = await db.TimerStartSubscriptions.AsNoTracking().SingleAsync(t => t.StartEventId == "daily", ct);
			async Task FireAsync(long ticks)
			{
				await using var worker = new BpmnDbContext(options);
				var runtime = new PersistentProcessExecutionRuntime(worker, Mock.Of<IServiceTaskRegistry>(), Mock.Of<IDecisionService>(),
					NullLogger<PersistentProcessExecutionRuntime>.Instance);
				await runtime.FireStartTimerAsync(definition.Id, "daily", ticks, new DateTime(ticks, DateTimeKind.Utc), ct);
			}

			await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailStart BEFORE INSERT ON ProcessInstances BEGIN SELECT RAISE(ABORT, 'synthetic failure'); END", ct);
			await Assert.ThrowsAsync<DbUpdateException>(() => FireAsync(timer.DueUtcTicks));
			Assert.Equal(timer.DueUtcTicks, await db.TimerStartSubscriptions.Where(t => t.StartEventId == "daily").Select(t => t.DueUtcTicks).SingleAsync(ct));
			Assert.False(await db.ProcessInstances.AnyAsync(ct));
			await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailStart", ct);
			await Task.WhenAll(Task.Run(() => FireAsync(timer.DueUtcTicks), ct), Task.Run(() => FireAsync(timer.DueUtcTicks), ct));
			var remaining = await db.TimerStartSubscriptions.AsNoTracking().SingleAsync(t => t.StartEventId == "daily", ct);
			Assert.Equal(1, remaining.Remaining);
			await FireAsync(remaining.DueUtcTicks);
			Assert.Equal(2, await db.ProcessInstances.CountAsync(ct));
			Assert.False(await db.TimerStartSubscriptions.AnyAsync(t => t.StartEventId == "daily", ct));
		}
		finally
		{
			File.Delete(filename);
		}
	}

	[Theory]
	[InlineData("<timeDate>2026-12-07T06:00:12Z</timeDate>", 12, null)]
	[InlineData("<timeDuration>PT12S</timeDuration>", 12, null)]
	[InlineData("<timeCycle>R2/PT12S</timeCycle>", 12, 24)]
	[InlineData("<timeCycle>1,3 * * * *</timeCycle>", 60, 180)]
	public async Task CalculatesInitialAndFollowingUtcDeadlines(string expression, int firstSeconds, int? secondSeconds)
	{
		var ct = TestContext.Current.CancellationToken;
		var anchor = new DateTime(2026, 12, 7, 6, 0, 0, DateTimeKind.Utc);
		var model = await new BpmnParser().ParseAsync(Monitoring.Replace("<timeCycle>0 6 * * *</timeCycle>", expression, StringComparison.Ordinal), ct);
		var daily = Assert.Single(BpmnTimerStarts.Register(model, anchor), t => t.StartEventId == "daily");
		Assert.Equal(anchor.AddSeconds(firstSeconds).Ticks, daily.DueUtcTicks);
		Assert.Equal(secondSeconds.HasValue ? anchor.AddSeconds(secondSeconds.Value).Ticks : (long?)null, BpmnTimerStarts.NextDueTicks(daily));
	}

	[Theory]
	[InlineData(1, 5)]
	[InlineData(7, 4)]
	public async Task BerlinCronUsesLocalSixOClockAcrossSeasons(int month, int utcHour)
	{
		var anchor = new DateTime(2026, month, 1, 0, 0, 0, DateTimeKind.Utc);
		var model = await new BpmnParser().ParseAsync(Monitoring, TestContext.Current.CancellationToken);
		var daily = Assert.Single(BpmnTimerStarts.Register(model, anchor, "Europe/Berlin"), t => t.StartEventId == "daily");
		Assert.Equal(anchor.AddHours(utcHour).Ticks, daily.DueUtcTicks);
		Assert.Equal(anchor.AddDays(1).AddHours(utcHour).Ticks, BpmnTimerStarts.NextDueTicks(daily));
	}
}
