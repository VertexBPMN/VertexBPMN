using System.Diagnostics;

namespace VertexBPMN.Api.Services;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Injected into the public MVC performance controller.")]
public sealed class PerformanceSampler(TimeProvider clock) : BackgroundService
{
	internal const int MaxSamples = 1440;
	internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
	private readonly Lock _gate = new();
	private readonly Queue<Sample> _samples = new(MaxSamples);
	private long _generation = 1;
	private long _activeGeneration = 1;
	private long _requestCount;
	private double _totalMilliseconds;
	private long _previousTick = clock.GetTimestamp();
	private TimeSpan _previousCpu = ReadCpu();
	private DateTimeOffset _changedAt = clock.GetUtcNow();

	internal sealed record Sample(DateTimeOffset Timestamp, double AvgCpuUsage, double AvgMemoryUsage, long TotalRequests, double? AvgResponseTime, double IntervalSeconds);
	internal long ActiveGeneration => Volatile.Read(ref _activeGeneration);

	internal void RecordRequest(long generation, TimeSpan elapsed)
	{
		lock (_gate)
		{
			if (generation != 0 && generation == _activeGeneration)
			{
				_requestCount++;
				_totalMilliseconds += elapsed.TotalMilliseconds;
			}
		}
	}

	internal object SetRunning(bool running)
	{
		lock (_gate)
		{
			if (running != (_activeGeneration != 0))
			{
				Volatile.Write(ref _activeGeneration, running ? ++_generation : 0);
				_requestCount = 0;
				_totalMilliseconds = 0;
				_previousCpu = ReadCpu();
				_previousTick = clock.GetTimestamp();
				_changedAt = clock.GetUtcNow();
			}
			return new { Running = running, ChangedAt = _changedAt, IntervalSeconds = Interval.TotalSeconds };
		}
	}

	internal Sample[] Read(int hours)
	{
		var cutoff = clock.GetUtcNow().AddHours(-hours);
		lock (_gate)
		{
			return [.. _samples.Where(sample => sample.Timestamp >= cutoff)];
		}
	}

	internal void Capture()
	{
		lock (_gate)
		{
			if (_activeGeneration == 0)
			{
				return;
			}
			var tick = clock.GetTimestamp();
			var seconds = clock.GetElapsedTime(_previousTick, tick).TotalSeconds;
			if (seconds <= 0)
			{
				return;
			}
			using var process = Process.GetCurrentProcess();
			var cpu = process.TotalProcessorTime;
			var percent = (cpu - _previousCpu).TotalSeconds * 100 / (Environment.ProcessorCount * seconds);
			if (_samples.Count == MaxSamples)
			{
				_samples.Dequeue();
			}
			_samples.Enqueue(new Sample(clock.GetUtcNow(), Math.Clamp(percent, 0, 100), process.WorkingSet64 / (1024d * 1024),
				_requestCount, _requestCount == 0 ? null : _totalMilliseconds / _requestCount, seconds));
			_requestCount = 0;
			_totalMilliseconds = 0;
			_previousCpu = cpu;
			_previousTick = tick;
		}
	}

	internal double? RecentCpu()
	{
		lock (_gate)
		{
			return _activeGeneration != 0 && _samples.LastOrDefault() is { } last && last.Timestamp >= _changedAt
				? last.AvgCpuUsage : null;
		}
	}

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		using var timer = new PeriodicTimer(Interval, clock);
		while (await timer.WaitForNextTickAsync(stoppingToken))
		{
			Capture();
		}
	}

	private static TimeSpan ReadCpu()
	{
		using var process = Process.GetCurrentProcess();
		return process.TotalProcessorTime;
	}
}
