using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Reflection;

// The runtime discovers this global type and static method by their exact names.
#pragma warning disable MA0047, RCS1110, S3903 // DOTNET_STARTUP_HOOKS requires the global type StartupHook.
internal static class StartupHook
#pragma warning restore MA0047, RCS1110, S3903
{
    internal static void Initialize()
    {
        var app = Assembly.GetEntryAssembly()?.GetName().Name;
        var output = Environment.GetEnvironmentVariable("VERTEXBPMN_CAPACITY_RESULTS");
        if (app is "VertexBPMN.Api" or "VertexBPMN.Studio" && !string.IsNullOrWhiteSpace(output))
        {
            _ = Task.Run(() => RecordAsync(app, output));
        }
    }

    private static async Task RecordAsync(string app, string output)
    {
        using var process = Process.GetCurrentProcess();
        using var listener = new MeterListener();
        var active = 0L;
        var connected = 0L;
        var locks = 0;
        var lockMeterObserved = 0;
        listener.InstrumentPublished = (instrument, owner) =>
        {
            if (instrument.Name is "aspnetcore.components.circuit.active" or "aspnetcore.components.circuit.connected" or "vertexbpmn.debug.instance_locks")
            {
                owner.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
        {
            if (instrument.Name == "aspnetcore.components.circuit.active")
            {
                Interlocked.Add(ref active, value);
            }
            else if (instrument.Name == "aspnetcore.components.circuit.connected")
            {
                Interlocked.Add(ref connected, value);
            }
        });
        listener.SetMeasurementEventCallback<int>((instrument, value, _, _) =>
        {
            if (instrument.Name == "vertexbpmn.debug.instance_locks")
            {
                Volatile.Write(ref locks, value);
                Volatile.Write(ref lockMeterObserved, 1);
            }
        });
        listener.Start();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        await using var writer = new StreamWriter(Path.Combine(output, $"{app}-{process.Id}.csv")) { AutoFlush = true };
        await writer.WriteLineAsync("utc,working_bytes,private_bytes,managed_bytes,gc_heap_bytes,allocated_total_bytes,gen0,gen1,gen2,circuits_active,circuits_connected,debug_locks,debug_meter_seen");
        for (var sample = 0; sample < 4096; sample++)
        {
            process.Refresh();
            listener.RecordObservableInstruments();
            var row = string.Create(CultureInfo.InvariantCulture,
                $"{DateTime.UtcNow:O},{process.WorkingSet64},{process.PrivateMemorySize64},{GC.GetTotalMemory(false)},{GC.GetGCMemoryInfo().HeapSizeBytes},{GC.GetTotalAllocatedBytes()},{GC.CollectionCount(0)},{GC.CollectionCount(1)},{GC.CollectionCount(2)},{Interlocked.Read(ref active)},{Interlocked.Read(ref connected)},{Volatile.Read(ref locks)},{Volatile.Read(ref lockMeterObserved)}");
            await writer.WriteLineAsync(row);
            await timer.WaitForNextTickAsync();
        }
    }
}
