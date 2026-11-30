using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using VertexBPMN.Application;

namespace PerformanceRunner.Perf;

internal static class DmnEvaluationProbe
{
    // Each invocation is one process. The cold case includes first use of FEEL and the JIT.
    public static void Run(string[] options)
    {
        if (options is not [var strategy, var model, var workload, var count]
            || strategy is not ("reparse" or "cache") || model is not ("table" or "graph")
            || workload is not ("cold" or "repeat" or "churn" or "parallel-churn")
            || !int.TryParse(count, CultureInfo.InvariantCulture, out var iterations) || iterations is < 1 or > 10_000
            || (workload == "cold" && iterations != 1))
        {
            throw new ArgumentException("Expected <reparse|cache> <table|graph> <cold|repeat|churn|parallel-churn> <iterations>. Cold requires 1.");
        }
        const string key = "target";
        var xml = CreateModel(model, key);
        var inputs = new Dictionary<string, object>(StringComparer.Ordinal) { ["x"] = 2 };
        var expected = model == "table" ? 3 : 324;
        var elapsed = new double[iterations];
        var allocated = new long[iterations];
        var cache = new DmnDecisionGraphCache();
        void Evaluate(string source, string entry)
        {
            var graph = strategy == "cache" ? cache.GetOrParse("measure", entry, source) : DmnDecisionGraph.Parse(source, entry);
            var result = graph.Evaluate(inputs);
            if (Convert.ToInt32(result["total"], CultureInfo.InvariantCulture) != expected)
            {
                throw new InvalidOperationException("The benchmark decision returned the wrong output.");
            }
        }
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = 4 };
        WarmUp(workload, parallel, () => Evaluate(xml, key));
        var before = RetainedHeap();
        void Measure(int i)
        {
            var distinct = workload is "churn" or "parallel-churn";
            var entry = distinct ? "target" + i.ToString(CultureInfo.InvariantCulture) : key;
            var source = distinct ? CreateModel(model, entry) : xml;
            var bytes = GC.GetAllocatedBytesForCurrentThread();
            var started = Stopwatch.GetTimestamp();
            Evaluate(source, entry);
            elapsed[i] = Stopwatch.GetElapsedTime(started).TotalMicroseconds;
            allocated[i] = GC.GetAllocatedBytesForCurrentThread() - bytes;
        }
        if (workload == "parallel-churn")
        {
            Parallel.For(0, iterations, parallel, Measure);
        }
        else
        {
            for (var i = 0; i < iterations; i++)
            {
                Measure(i);
            }
        }
        var retained = RetainedHeap() - before;
        GC.KeepAlive(cache);
        Array.Sort(elapsed);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            processId = Environment.ProcessId, strategy, model, workload, iterations,
            bytesPerOperation = allocated.Average(), retainedBytes = retained,
            p50Us = Percentile(elapsed, 50), p95Us = Percentile(elapsed, 95), p99Us = Percentile(elapsed, 99),
            samplesUs = elapsed
        }));
    }

    private static void WarmUp(string workload, ParallelOptions parallel, Action evaluate)
    {
        if (workload == "parallel-churn")
        {
            Parallel.For(0, 16, parallel, _ => evaluate());
        }
        else if (workload != "cold")
        {
            for (var i = 0; i < 10; i++)
            {
                evaluate();
            }
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "S1215", Justification = "This measurement explicitly compares the retained managed heap after a full collection.")]
    private static long RetainedHeap() => GC.GetTotalMemory(forceFullCollection: true);

    private static double Percentile(double[] sorted, int percentile)
    {
        var rank = (int)Math.Ceiling(sorted.Length * percentile / 100d);
        return sorted[rank - 1];
    }

    private static string CreateModel(string model, string key)
    {
        const string open = "<definitions xmlns='https://www.omg.org/spec/DMN/20191111/MODEL/' namespace='urn:vertex:measure'>";
        if (model == "table")
        {
            return open + $"<decision id='{key}' name='target'><decisionTable hitPolicy='UNIQUE'><input id='input'><inputExpression typeRef='number'><text>x</text></inputExpression></input><output id='output' name='total' typeRef='number'/><rule><inputEntry><text>-</text></inputEntry><outputEntry><text>x + 1</text></outputEntry></rule></decisionTable></decision></definitions>";
        }
        var xml = new StringBuilder(open);
        var names = Enumerable.Range(0, 24).Select(i => "d" + i.ToString(CultureInfo.InvariantCulture)).ToArray();
        for (var i = 0; i < names.Length; i++)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<decision id='{names[i]}' name='{names[i]}'><variable name='{names[i]}' typeRef='number'/><literalExpression><text>x + {i}</text></literalExpression></decision>");
        }
        xml.Append(CultureInfo.InvariantCulture, $"<decision id='{key}' name='total'><variable name='total' typeRef='number'/>");
        foreach (var name in names)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<informationRequirement><requiredDecision href='#{name}'/></informationRequirement>");
        }
        return xml.Append("<literalExpression><text>").AppendJoin(" + ", names).Append("</text></literalExpression></decision></definitions>").ToString();
    }
}
