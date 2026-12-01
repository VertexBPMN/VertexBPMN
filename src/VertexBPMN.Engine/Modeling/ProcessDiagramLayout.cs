using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using VertexBPMN.Domain.Model.Bpmn;

namespace VertexBPMN.Engine.Modeling;

public sealed class ProcessDiagramLayout(ModelingXmlLimits limits)
{
	private static readonly XNamespace Bpmn = ModelingXmlReader.Bpmn;
	private static readonly XNamespace BpmnDi = "http://www.omg.org/spec/BPMN/20100524/DI";
	private static readonly XNamespace Dc = "http://www.omg.org/spec/DD/20100524/DC";
	private static readonly XNamespace Di = "http://www.omg.org/spec/DD/20100524/DI";

	public ModelingXmlResult Apply(string xml, CancellationToken cancellationToken)
	{
		// A diagram adds one shape/bounds pair per visible node and an edge with waypoints per flow.
		var diagramLimits = limits with { MaxElements = (int)Math.Min(int.MaxValue, (limits.MaxElements * 8L) + 2) };
		var (document, error) = ModelingXmlReader.Read(xml, diagramLimits, cancellationToken);
		if (error is { } diagnostic)
		{
			return new(xml, [diagnostic]);
		}
		var root = document!.Root!;
		if (root.Elements(BpmnDi + "BPMNDiagram").Any())
		{
			return new(xml, []);
		}
		if (root.DescendantsAndSelf().Count() > limits.MaxElements)
		{
			return Failure(xml, "MODEL-XML-ELEMENTS", null);
		}
		var processes = root.Elements(Bpmn + "process").Take(2).ToArray();
		if (root.Name != Bpmn + "definitions" || processes.Length != 1 || processes[0].Attribute("id") is null)
		{
			return Failure(xml, "LAYOUT-PROCESS", null);
		}
		var process = processes[0];
		var unsupported = process.Elements().FirstOrDefault(e => !ProcessModelValidator.IsNode(e) &&
			e.Name != Bpmn + "sequenceFlow" && e.Name != Bpmn + "extensionElements" && e.Name != Bpmn + "documentation");
		if (unsupported is not null || root.Elements(Bpmn + "collaboration").Any())
		{
			return Failure(xml, "LAYOUT-UNSUPPORTED", (string?)unsupported?.Attribute("id"));
		}
		var ids = root.DescendantsAndSelf().Attributes("id").Select(a => a.Value).ToArray();
		var usedIds = ids.ToHashSet(StringComparer.Ordinal);
		var nodes = process.Elements().Where(ProcessModelValidator.IsNode).ToArray();
		var flows = process.Elements(Bpmn + "sequenceFlow").ToArray();
		if (nodes.Length == 0 || ids.Length != usedIds.Count || nodes.Concat(flows).Any(e => string.IsNullOrWhiteSpace((string?)e.Attribute("id"))))
		{
			return Failure(xml, "LAYOUT-ID", (string?)process.Attribute("id"));
		}
		var visible = nodes.Select(Id).ToHashSet(StringComparer.Ordinal);
		var brokenFlow = flows.FirstOrDefault(f => !visible.Contains((string?)f.Attribute("sourceRef") ?? "") ||
			!visible.Contains((string?)f.Attribute("targetRef") ?? ""));
		if (brokenFlow is not null)
		{
			return Failure(xml, "DEP-FLOW-ENDPOINT", Id(brokenFlow));
		}
		var positions = PositionNodes(nodes, flows, cancellationToken);
		root.Add(CreateDiagram(process, nodes, flows, usedIds, positions));
		var result = document.ToString(SaveOptions.DisableFormatting);
		return Encoding.UTF8.GetByteCount(result) > limits.MaxBytes ? Failure(xml, "MODEL-XML-SIZE", Id(process)) : new(result, []);
	}

	private static XElement CreateDiagram(XElement process, XElement[] nodes, XElement[] flows, HashSet<string> usedIds,
		Dictionary<string, Bounds> positions)
	{
		var diagram = new XElement(BpmnDi + "BPMNDiagram", new XAttribute("id", AllocateId("Diagram", usedIds)));
		var plane = new XElement(BpmnDi + "BPMNPlane", new XAttribute("id", AllocateId("Plane", usedIds)), new XAttribute("bpmnElement", Id(process)));
		diagram.Add(plane);
		foreach (var node in nodes)
		{
			var bounds = positions[Id(node)];
			var shape = new XElement(BpmnDi + "BPMNShape", new XAttribute("id", AllocateId(Id(node) + "_di", usedIds)),
				new XAttribute("bpmnElement", Id(node)), new XElement(Dc + "Bounds",
					new XAttribute("x", bounds.X), new XAttribute("y", bounds.Y), new XAttribute("width", bounds.Width), new XAttribute("height", bounds.Height)));
			if (node.Name == Bpmn + "subProcess")
			{
				shape.SetAttributeValue("isExpanded", false);
			}
			plane.Add(shape);
		}
		foreach (var flow in flows)
		{
			var from = positions[(string)flow.Attribute("sourceRef")!];
			var to = positions[(string)flow.Attribute("targetRef")!];
			var edge = new XElement(BpmnDi + "BPMNEdge", new XAttribute("id", AllocateId(Id(flow) + "_di", usedIds)), new XAttribute("bpmnElement", Id(flow)));
			edge.Add(Point(from.X + from.Width, from.Y + (from.Height / 2)));
			if (from == to)
			{
				edge.Add(Point(from.X + from.Width + 20, from.Y + (from.Height / 2)), Point(from.X + from.Width + 20, from.Y - 20),
					Point(from.X + (from.Width / 2), from.Y - 20), Point(from.X + (from.Width / 2), from.Y));
			}
			else
			{
				edge.Add(Point(to.X, to.Y + (to.Height / 2)));
			}
			plane.Add(edge);
		}
		return diagram;
	}

	private static Dictionary<string, Bounds> PositionNodes(XElement[] nodes, XElement[] flows, CancellationToken cancellationToken)
	{
		var outgoing = flows.ToLookup(f => (string)f.Attribute("sourceRef")!, f => (string)f.Attribute("targetRef")!, StringComparer.Ordinal);
		var levels = new Dictionary<string, int>(StringComparer.Ordinal);
		var queue = new Queue<string>();
		foreach (var start in nodes.Where(n => n.Name == Bpmn + "startEvent"))
		{
			levels.Add(Id(start), 0);
			queue.Enqueue(Id(start));
		}
		while (queue.TryDequeue(out var id))
		{
			cancellationToken.ThrowIfCancellationRequested();
			foreach (var next in outgoing[id].Where(next => levels.TryAdd(next, levels[id] + 1)))
			{
				queue.Enqueue(next);
			}
		}
		var rows = new Dictionary<int, int>();
		var result = new Dictionary<string, Bounds>(StringComparer.Ordinal);
		foreach (var node in nodes)
		{
			var level = levels.GetValueOrDefault(Id(node));
			var row = rows.GetValueOrDefault(level);
			rows[level] = row + 1;
			var (width, height) = node.Name.LocalName switch
			{
				"startEvent" or "endEvent" => (36, 36),
				"exclusiveGateway" or "parallelGateway" => (50, 50),
				_ => (110, 80)
			};
			result.Add(Id(node), new Bounds(60 + (level * 180), 60 + (row * 130), width, height));
		}
		return result;
	}

	private static string AllocateId(string basis, HashSet<string> ids)
	{
		var id = basis;
		var suffix = 0;
		while (!ids.Add(id))
		{
			id = string.Create(CultureInfo.InvariantCulture, $"{basis}_{++suffix}");
		}
		return id;
	}

	private static XElement Point(int x, int y) => new(Di + "waypoint", new XAttribute("x", x), new XAttribute("y", y));

	private static string Id(XElement element) => (string)element.Attribute("id")!;

	private static ModelingXmlResult Failure(string xml, string code, string? id) =>
		new(xml, [new ValidationDiagnostic(code, ValidationSeverity.Error, "Prozesstyp, Element-IDs und Flussreferenzen für das Layout prüfen.", id, "Layout")]);

	[StructLayout(LayoutKind.Auto)]
	private readonly record struct Bounds(int X, int Y, int Width, int Height);
}
