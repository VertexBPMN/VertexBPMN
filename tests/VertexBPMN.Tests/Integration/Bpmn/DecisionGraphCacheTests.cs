using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using VertexBPMN.Application;
using VertexBPMN.Infrastructure.Persistence.InMemory;

namespace VertexBPMN.Tests.Integration.Bpmn;

public sealed class DecisionGraphCacheTests
{
    private const string Model = """
        <definitions xmlns="https://www.omg.org/spec/DMN/20191111/MODEL/"><decision id="d" name="value"><variable name="value" typeRef="number"/><literalExpression><text>x + 1</text></literalExpression></decision></definitions>
        """;

    [Fact]
    public async Task RedeploymentReevaluatesNewContentForItsOwnTenant()
    {
        var repo = new InMemoryDecisionRepository();
        var cache = new DmnDecisionGraphCache();
        var writer = new DecisionService(NullLogger<DecisionService>.Instance, repo, cache);
        var reader = new DecisionService(NullLogger<DecisionService>.Instance, repo, cache);
        var input = new Dictionary<string, object>(StringComparer.Ordinal) { ["x"] = 5 };
        await writer.DeployAsync("d", "decision", Model, "tenant-a");
        await writer.DeployAsync("d", "decision", Model, "tenant-b");
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(6, Convert.ToInt32((await reader.EvaluateDecisionByKeyAsync("d", input, "tenant-a", ct)).Variables["value"], CultureInfo.InvariantCulture));
        Assert.NotSame(cache.GetOrParse("tenant-a", "d", Model), cache.GetOrParse("tenant-b", "d", Model));
        await writer.DeployAsync("d", "decision", Model.Replace("x + 1", "x + 3", StringComparison.Ordinal), "tenant-a");
        Assert.Equal(8, Convert.ToInt32((await reader.EvaluateDecisionByKeyAsync("d", input, "tenant-a", ct)).Variables["value"], CultureInfo.InvariantCulture));
        Assert.Equal(6, Convert.ToInt32((await reader.EvaluateDecisionByKeyAsync("d", input, "tenant-b", ct)).Variables["value"], CultureInfo.InvariantCulture));
    }

    [Fact]
    public void EvictsLeastRecentlyUsedGraphAndBypassesOversizedModels()
    {
        var budget = 2 * (Model.Length + 2);
        var cache = new DmnDecisionGraphCache(2, budget);
        var a = cache.GetOrParse("a", "d", Model);
        var b = cache.GetOrParse("b", "d", Model);
        Assert.Same(a, cache.GetOrParse("a", "d", new string(Model.AsSpan())));
        cache.GetOrParse("c", "d", Model);
        Assert.NotSame(b, cache.GetOrParse("b", "d", Model));
        Assert.InRange(cache.Size.Characters, 1, budget);
        var oversized = Model + new string(' ', budget);
        Assert.NotSame(cache.GetOrParse("a", "d", oversized), cache.GetOrParse("a", "d", oversized));
        Assert.Equal(2, cache.Size.Count);
        var exact = cache.GetOrParse("a", "d", Model);
        Assert.NotSame(exact, cache.GetOrParse("a", "d", Model + " "));
    }

    [Fact]
    public void FailedParseReleasesTheEntryAndAllowsCorrectedXml()
    {
        var cache = new DmnDecisionGraphCache(1, 4096);
        Assert.Throws<System.Xml.XmlException>(() => cache.GetOrParse(null, "d", "<broken"));
        Assert.Equal((0, 0L), cache.Size);
        Assert.Same(cache.GetOrParse(null, "d", Model), cache.GetOrParse(null, "d", Model));
        Assert.Equal(1, cache.Size.Count);
    }

    [Fact]
    public async Task ParallelCallersShareParsingAndKeepIndependentEvaluationInputsAndBoundedEntries()
    {
        var budget = 4 * (Model.Length + 10);
        var cache = new DmnDecisionGraphCache(4, budget);
        var shared = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Run(() =>
        {
            var graph = cache.GetOrParse("shared", "d", Model);
            var value = graph.Evaluate(new Dictionary<string, object>(StringComparer.Ordinal) { ["x"] = i });
            Assert.Equal(i + 1, Convert.ToInt32(value["value"], CultureInfo.InvariantCulture));
            return graph;
        }, TestContext.Current.CancellationToken)));
        Assert.All(shared, graph => Assert.Same(shared[0], graph));
        await Parallel.ForEachAsync(Enumerable.Range(0, 24), new ParallelOptions
        {
            MaxDegreeOfParallelism = 4, CancellationToken = TestContext.Current.CancellationToken
        }, (i, _) =>
        {
            cache.GetOrParse(i.ToString(CultureInfo.InvariantCulture), "d", Model);
            var size = cache.Size;
            Assert.InRange(size.Count, 1, 4);
            Assert.InRange(size.Characters, 1, budget);
            return ValueTask.CompletedTask;
        });
    }
}
