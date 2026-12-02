using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using VertexBPMN.Application.Import;
using VertexBPMN.Domain.Model.Bpmn;
using VertexBPMN.Engine.Parsing;

namespace VertexBPMN.Tests.Unit.Application;

public sealed class N8nCorpusTests
{
	private static string FixtureDirectory => Path.Combine(AppContext.BaseDirectory, "TestData", "Fixtures", "n8n");

	[Fact]
	public async Task AllFixturesMatchTheirGoldensAndProduceReproducibleModels()
	{
		var ct = TestContext.Current.CancellationToken;
		var files = Directory.GetFiles(FixtureDirectory, "*.json").Where(f => !f.EndsWith(".golden.json", StringComparison.Ordinal))
			.Order(StringComparer.Ordinal).ToArray();
		Assert.True(files.Length >= 25);
		Assert.Equal(files.Length, Directory.GetFiles(FixtureDirectory, "*.golden.json").Length);
		var importer = new N8nWorkflowImporter();
		var byType = new SortedDictionary<string, Dictionary<N8nImportDisposition, int>>(StringComparer.Ordinal);
		foreach (var file in files)
		{
			var source = await File.ReadAllTextAsync(file, ct);
			var imported = importer.Import(source);
			var repeated = importer.Import(source);
			Assert.DoesNotContain("PRIVATE_N8N_CORPUS", imported.BpmnXml + JsonSerializer.Serialize(imported.Report), StringComparison.Ordinal);
			Assert.Equal(imported.BpmnXml, repeated.BpmnXml);
			Assert.Equal(imported.Report.ToArray(), repeated.Report.ToArray());
			var xml = XDocument.Parse(imported.BpmnXml);
			N8nDiagramTests.AssertGeometry(xml);
			var ids = xml.Descendants().Attributes("id").Select(a => XmlConvert.VerifyNCName(a.Value)).ToArray();
			Assert.Equal(ids.Length, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
			var starts = xml.Descendants().Where(e => e.Name.LocalName == "startEvent").Select(e => (string)e.Attribute("id")!).ToHashSet(StringComparer.Ordinal);
			Assert.DoesNotContain(xml.Descendants().Where(e => e.Name.LocalName == "sequenceFlow"), f => starts.Contains((string)f.Attribute("targetRef")!));
			using var export = JsonDocument.Parse(source);
			foreach (var node in export.RootElement.GetProperty("nodes").EnumerateArray())
			{
				Assert.Contains(imported.Report, r => r.NodeName == node.GetProperty("name").GetString() && r.NodeType == node.GetProperty("type").GetString());
			}
			var model = await new BpmnParser().ParseAsync(imported.BpmnXml, ct);
			if (imported.Report.All(i => i.Disposition != N8nImportDisposition.Unsupported))
			{
				Assert.DoesNotContain(BpmnDeploymentValidator.Validate(model), d => d.Severity == ValidationSeverity.Error);
			}
			var golden = JsonSerializer.Deserialize<Golden>(await File.ReadAllTextAsync(Path.ChangeExtension(file, ".golden.json"), ct), JsonSerializerOptions.Web)!;
			CheckGolden(Path.GetFileName(file), imported.Report, golden);
			foreach (var item in imported.Report)
			{
				if (!byType.TryGetValue(item.NodeType, out var counts))
				{
					byType[item.NodeType] = counts = [];
				}
				counts[item.Disposition] = counts.GetValueOrDefault(item.Disposition) + 1;
			}
		}

		var report = Report(files, byType);
		const string name = "2026-12-01-n8n-import-abdeckung.md";
		await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, name), report, ct);
		var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
		var committed = await File.ReadAllTextAsync(Path.Combine(repo, "docs", "reviews", name), ct);
		Assert.Equal(committed.ReplaceLineEndings("\n"), report);
	}

	[Fact]
	public async Task RejectedInputsRespectConfiguredLimits()
	{
		var ct = TestContext.Current.CancellationToken;
		var directory = Path.Combine(FixtureDirectory, "rejected");
		var cases = Directory.GetFiles(directory, "*.golden.json");
		Assert.Equal(6, cases.Length);
		foreach (var goldenFile in cases)
		{
			var expected = JsonSerializer.Deserialize<Rejection>(await File.ReadAllTextAsync(goldenFile, ct), JsonSerializerOptions.Web)!;
			var importer = new N8nWorkflowImporter(Microsoft.Extensions.Options.Options.Create(expected.Limits));
			var workflow = await File.ReadAllTextAsync(goldenFile.Replace(".golden.json", ".json", StringComparison.Ordinal), ct);
			var failure = Record.Exception(() => importer.Import(workflow));
			Assert.Equal(expected.Failure, failure?.GetType().Name);
		}
	}

	private sealed record Rejection(N8nImportLimits Limits, string Failure);
	private sealed record Golden(Dictionary<string, int> Dispositions, Dictionary<string, int> Codes);

	private static void CheckGolden(string fixture, IReadOnlyList<N8nImportReportItem> report, Golden expected)
	{
		Assert.All(report, item => Assert.False(string.IsNullOrEmpty(item.Code), fixture));
		var actual = report.CountBy(r => r.Code!, StringComparer.Ordinal).OrderBy(k => k.Key, StringComparer.Ordinal);
		Assert.Equal(expected.Codes.OrderBy(k => k.Key, StringComparer.Ordinal), actual);
		foreach (var disposition in Enum.GetValues<N8nImportDisposition>())
		{
			Assert.True(expected.Dispositions[disposition.ToString()] == report.Count(r => r.Disposition == disposition), fixture);
		}
	}

	private static string Report(string[] files, SortedDictionary<string, Dictionary<N8nImportDisposition, int>> byType)
	{
		var sb = new StringBuilder("# N4 – Abdeckung des n8n-Importkorpus\n\n");
		var real = files.Count(f => Path.GetFileName(f).StartsWith("anonymized-", StringComparison.Ordinal));
		sb.Append(CultureInfo.InvariantCulture, $"{files.Length - real} synthetische Fixtures und {real} anonymisierter Nutzerexport. ");
		sb.Append("Gezählt werden Berichtseinträge. Die Zeilen für Workflow-Einstellungen und Verbindungen sind Zusatzdiagnosen. ");
		sb.Append("IF und Switch sind mit synthetischen Exportformaten geprüft. Der reale Export enthält keinen dieser Knoten.\n\n");
		sb.Append("| Knotentyp | Migrated | NeedsReview | Unsupported |\n|---|---:|---:|---:|\n");
		foreach (var (type, counts) in byType)
		{
			sb.Append(CultureInfo.InvariantCulture, $"| {type} | {counts.GetValueOrDefault(N8nImportDisposition.Migrated)} | {counts.GetValueOrDefault(N8nImportDisposition.NeedsReview)} | {counts.GetValueOrDefault(N8nImportDisposition.Unsupported)} |\n");
		}
		return sb.ToString();
	}

	[Fact]
	public async Task FiveHundredNodesStayBelowTwoSecondsAtP95()
	{
		const int count = 500;
		var nodes = Enumerable.Range(0, count).Select(i => new { name = $"step{i}", type = "n8n-nodes-base.noOp", position = new[] { i * 240, 0 } }).ToArray();
		var connections = nodes.Zip(nodes.Skip(1)).ToDictionary(p => p.First.name,
			p => new { main = new[] { new[] { new { node = p.Second.name } } } }, StringComparer.Ordinal);
		var source = JsonSerializer.Serialize(new { nodes, connections });
		var importer = new N8nWorkflowImporter();
		Assert.Equal(count, importer.Import(source).Report.Count);
		var elapsed = new double[20];
		for (var i = 0; i < elapsed.Length; i++)
		{
			var start = Stopwatch.GetTimestamp();
			var result = importer.Import(source);
			elapsed[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
			Assert.Equal(count, result.Report.Count);
		}
		Array.Sort(elapsed);
		var p95 = elapsed[18];
		await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, "n8n-import-performance.txt"),
			string.Create(CultureInfo.InvariantCulture, $"500 nodes; 20 imports; P95 {p95:F2} ms"), TestContext.Current.CancellationToken);
		Assert.True(p95 <= 2000, string.Create(CultureInfo.InvariantCulture, $"P95 {p95:F2} ms exceeds 2000 ms."));
	}
}
