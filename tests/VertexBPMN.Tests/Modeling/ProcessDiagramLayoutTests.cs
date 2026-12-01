using System.Diagnostics;
using System.Globalization;
using System.Xml.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using VertexBPMN.Engine.Execution;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Engine.Parsing;

namespace VertexBPMN.Tests.Modeling;

public sealed class ProcessDiagramLayoutTests(ITestOutputHelper output)
{
	private static readonly XNamespace Bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
	private static readonly XNamespace BpmnDi = "http://www.omg.org/spec/BPMN/20100524/DI";
	private static readonly XNamespace Dc = "http://www.omg.org/spec/DD/20100524/DC";
	private static readonly XNamespace Di = "http://www.omg.org/spec/DD/20100524/DI";

	public static TheoryData<int> DiagramCases => new(Enumerable.Range(0, 20));

	[Theory]
	[MemberData(nameof(DiagramCases))]
	public void EveryVisibleNodeAndFlowHasStableGeometry(int fixture)
	{
		var nodes = new[] { "userTask", "serviceTask", "exclusiveGateway", "parallelGateway", "subProcess" };
		var model = MakeChain(2 + fixture, i => nodes[(i + fixture) % nodes.Length]);
		var process = model.Root!.Element(Bpmn + "process")!;
		if (fixture % 2 == 0)
		{
			process.Add(Flow("branch", "start", "end"));
		}
		if (fixture % 3 == 0)
		{
			process.Add(Flow("loop", "n0", "n0"));
		}
		var xml = model.ToString();
		var service = new ProcessDiagramLayout(new());
		var result = service.Apply(xml, TestContext.Current.CancellationToken);
		Assert.Empty(result.Diagnostics);
		var diagram = XDocument.Parse(result.Xml);
		var shapes = diagram.Descendants(BpmnDi + "BPMNShape").ToDictionary(e => (string)e.Attribute("bpmnElement")!, StringComparer.Ordinal);
		var edges = diagram.Descendants(BpmnDi + "BPMNEdge").ToDictionary(e => (string)e.Attribute("bpmnElement")!, StringComparer.Ordinal);
		var nodesById = process.Elements().Where(n => n.Name != Bpmn + "sequenceFlow").ToDictionary(n => (string)n.Attribute("id")!, StringComparer.Ordinal);
		Assert.Equal(nodesById.Keys.Order(StringComparer.Ordinal), shapes.Keys.Order(StringComparer.Ordinal));
		Assert.Equal(process.Elements(Bpmn + "sequenceFlow").Select(e => (string)e.Attribute("id")!).Order(StringComparer.Ordinal), edges.Keys.Order(StringComparer.Ordinal));
		foreach (var (id, shape) in shapes)
		{
			var box = shape.Element(Dc + "Bounds")!;
			Assert.True((int)box.Attribute("width")! > 0 && (int)box.Attribute("height")! > 0);
			Assert.DoesNotContain(shapes, item => item.Key != id && Overlaps(box, item.Value.Element(Dc + "Bounds")!));
			if (nodesById[id].Name == Bpmn + "subProcess")
			{
				Assert.Equal("false", (string?)shape.Attribute("isExpanded"));
			}
		}
		Assert.All(edges.Values, e => Assert.True(e.Elements(Di + "waypoint").Count() >= 2));
		Assert.Equal(result.Xml, service.Apply(result.Xml, TestContext.Current.CancellationToken).Xml);
		Assert.Equal(result.Xml, service.Apply(xml, TestContext.Current.CancellationToken).Xml);
	}

	[Fact]
	public void ExistingDiagramIncludingCommentsAndWhitespaceIsPreserved()
	{
		const string xml = """<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:d="http://www.omg.org/spec/BPMN/20100524/DI">  <!-- unverändert --> <process id="p"/> <d:BPMNDiagram id="existing"/> </definitions>""";
		var result = new ProcessDiagramLayout(new()).Apply(xml, TestContext.Current.CancellationToken);
		Assert.Empty(result.Diagnostics);
		Assert.Equal(xml, result.Xml);
	}

	[Theory]
	[InlineData("scriptTask", "LAYOUT-UNSUPPORTED")]
	[InlineData("messageFlow", "LAYOUT-UNSUPPORTED")]
	public void UnsupportedElementsReturnOriginalDocument(string name, string code)
	{
		var xml = MakeChain(1, _ => name).ToString();
		var result = new ProcessDiagramLayout(new()).Apply(xml, TestContext.Current.CancellationToken);
		Assert.Equal(xml, result.Xml);
		Assert.Equal(code, Assert.Single(result.Diagnostics).Code);
	}

	[Fact]
	public async Task TwoHundredModelElementsMeetLatencyBudget()
	{
		// 99 intermediate tasks, two events and 100 flows make 201 flow elements.
		var xml = MakeChain(99, _ => "userTask").ToString(SaveOptions.DisableFormatting);
		var parser = new BpmnParser();
		var validator = new ProcessModelValidator(parser, new DeterministicSimulationService(parser, NullLogger<DeterministicSimulationService>.Instance), new());
		var layout = new ProcessDiagramLayout(new());
		var token = TestContext.Current.CancellationToken;
		var samples = new List<double>();
		for (var i = 0; i <= 20; i++)
		{
			var start = Stopwatch.GetTimestamp();
			var diagnostics = await validator.ValidateAsync(xml, token);
			var diagram = layout.Apply(xml, token);
			var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
			Assert.Empty(diagnostics);
			Assert.Empty(diagram.Diagnostics);
			if (i > 0)
			{
				samples.Add(elapsed);
			}
		}
		var p95 = samples.Order().ElementAt(18);
		output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"20 Messungen, P95 {p95:F2} ms"));
		Assert.True(p95 <= 500, string.Create(CultureInfo.InvariantCulture, $"P95 {p95:F2} ms"));
	}

	private static XDocument MakeChain(int count, Func<int, string> type)
	{
		var process = new XElement(Bpmn + "process", new XAttribute("id", "p"),
			new XElement(Bpmn + "startEvent", new XAttribute("id", "start")), new XElement(Bpmn + "endEvent", new XAttribute("id", "end")));
		var previous = "start";
		for (var i = 0; i < count; i++)
		{
			var id = string.Create(CultureInfo.InvariantCulture, $"n{i}");
			var node = new XElement(Bpmn + type(i), new XAttribute("id", id));
			if (node.Name == Bpmn + "subProcess")
			{
				node.Add(new XElement(Bpmn + "userTask", new XAttribute("id", id + "_hidden")));
			}
			process.Add(node, Flow(id + "_in", previous, id));
			previous = id;
		}
		process.Add(Flow("finish", previous, "end"));
		return new XDocument(new XElement(Bpmn + "definitions", process));
	}

	[Fact]
	public void GeneratedDiagramMustFitTheSameByteBudgetForReload()
	{
		var xml = MakeChain(2, _ => "userTask").ToString();
		var result = new ProcessDiagramLayout(new ModelingXmlLimits(MaxBytes: xml.Length + 10)).Apply(xml, TestContext.Current.CancellationToken);
		Assert.Equal("MODEL-XML-SIZE", Assert.Single(result.Diagnostics).Code);
		Assert.Equal(xml, result.Xml);
	}

	private static XElement Flow(string id, string source, string target) => new(Bpmn + "sequenceFlow",
		new XAttribute("id", id), new XAttribute("sourceRef", source), new XAttribute("targetRef", target));

	private static bool Overlaps(XElement left, XElement right)
	{
		static int Get(XElement e, string name) => (int)e.Attribute(name)!;
		return Get(left, "x") < Get(right, "x") + Get(right, "width") && Get(right, "x") < Get(left, "x") + Get(left, "width")
			&& Get(left, "y") < Get(right, "y") + Get(right, "height") && Get(right, "y") < Get(left, "y") + Get(left, "height");
	}
}
