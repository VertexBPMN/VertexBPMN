using System.Data.Common;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.AiModels;

public sealed partial class AiModelApiTests
{
	[Fact]
	public async Task RollingMinuteExpiresAtExactlySixtySecondsAsync()
	{
		var clock = new QuotaClock();
		await using var testApi = AiModelApiFixture.WithTestServices(services => services.AddSingleton<TimeProvider>(clock));
		await testApi.InitializeAsync();
		var path = await PrepareQuotaAsync(testApi, _tenant,
			[clock.UtcNow.AddMinutes(-1).UtcTicks, .. Enumerable.Repeat(clock.UtcNow.AddMinutes(-1).UtcTicks + 1, 9)]);

		Assert.Equal(HttpStatusCode.OK, (await testApi.SendAsync(HttpMethod.Post, path, Admin, _tenant)).Status);
		Assert.Equal(HttpStatusCode.TooManyRequests, (await testApi.SendAsync(HttpMethod.Post, path, Admin, _tenant)).Status);
		Assert.Equal(1, testApi.ProbeCalls);
		var first = clock.UtcNow.UtcTicks;
		clock.UtcNow = clock.UtcNow.AddTicks(1);
		Assert.Equal(HttpStatusCode.OK, (await testApi.SendAsync(HttpMethod.Post, path, Admin, _tenant)).Status);
		Assert.Equal(2, testApi.ProbeCalls);
		Assert.Equal([first, first + 1], await ReadHistoryAsync(testApi, _tenant));
	}

	[Fact]
	public async Task RacingReservationsAdmitExactlyTenAndPreserveOtherTenantQuotaAsync()
	{
		const int concurrent = 12;
		var clock = new QuotaClock();
		var collision = new FirstQuotaWrites(concurrent);
		await using var testApi = AiModelApiFixture.WithTestServices(services =>
		{
			services.AddSingleton<TimeProvider>(clock);
			services.ConfigureDbContext<BpmnDbContext>(options => options.AddInterceptors(collision));
		});
		await testApi.InitializeAsync();
		var path = await PrepareQuotaAsync(testApi, _tenant, []);
		var other = $"m4-{Guid.NewGuid():N}";
		var independent = await PrepareQuotaAsync(testApi, other, []);

		var results = await Task.WhenAll(Enumerable.Range(0, concurrent)
			.Select(_ => testApi.SendAsync(HttpMethod.Post, path, Admin, _tenant)));
		Assert.Equal(10, results.Count(result => result.Status == HttpStatusCode.OK));
		Assert.Equal(2, results.Count(result => result.Status == HttpStatusCode.TooManyRequests));
		Assert.Equal(10, testApi.ProbeCalls);
		Assert.True(collision.LostCompares > 0);
		Assert.Equal(Enumerable.Repeat(clock.UtcNow.UtcTicks, 10), await ReadHistoryAsync(testApi, _tenant));
		Assert.Equal(HttpStatusCode.OK, (await testApi.SendAsync(HttpMethod.Post, independent, Admin, other)).Status);
		Assert.Equal(11, testApi.ProbeCalls);
		Assert.Equal([clock.UtcNow.UtcTicks], await ReadHistoryAsync(testApi, other));
	}

	private static async Task<string> PrepareQuotaAsync(AiModelApiFixture api, string tenant, long[] history)
	{
		var response = await api.SendAsync(HttpMethod.Post, "connections", Admin, tenant, Local());
		Assert.Equal(HttpStatusCode.Created, response.Status);
		await using var scope = api.Scope();
		var db = scope.ServiceProvider.GetRequiredService<BpmnDbContext>();
		db.AiTenantSettings.Add(new AiTenantSettings { TenantId = tenant, TestRequestTicksJson = JsonSerializer.Serialize(history) });
		await db.SaveChangesAsync(Token);
		return $"connections/{response.Json.GetProperty("id").GetGuid():D}/test";
	}

	private static async Task<long[]> ReadHistoryAsync(AiModelApiFixture api, string tenant)
	{
		await using var scope = api.Scope();
		var queries = new AiModelQueries(scope.ServiceProvider.GetRequiredService<BpmnDbContext>(), tenant);
		return JsonSerializer.Deserialize<long[]>(await queries.Settings.Select(s => s.TestRequestTicksJson).SingleAsync(Token))!;
	}

	private sealed class QuotaClock : TimeProvider
	{
		internal DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
		public override DateTimeOffset GetUtcNow() => UtcNow;
	}

	private sealed class FirstQuotaWrites(int participants) : DbCommandInterceptor
	{
		private readonly TaskCompletionSource _allSelected = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private int _arrivals;
		private int _lostCompares;
		internal int LostCompares => Volatile.Read(ref _lostCompares);

		public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
			InterceptionResult<int> result, CancellationToken cancellationToken = default)
		{
			if (IsQuotaWrite(command) && Interlocked.Increment(ref _arrivals) <= participants)
			{
				if (Volatile.Read(ref _arrivals) == participants)
				{
					_allSelected.TrySetResult();
				}
				await _allSelected.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
			}
			return result;
		}

		public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
			int result, CancellationToken cancellationToken = default)
		{
			if (IsQuotaWrite(command) && result == 0)
			{
				Interlocked.Increment(ref _lostCompares);
			}
			return ValueTask.FromResult(result);
		}

		private static bool IsQuotaWrite(DbCommand command) => command.CommandText.StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)
			&& command.CommandText.Contains("AiTenantSettings", StringComparison.Ordinal)
			&& command.CommandText.Contains("TestRequestTicksJson", StringComparison.Ordinal);
	}
}
