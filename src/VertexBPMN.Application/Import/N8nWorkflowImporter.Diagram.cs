using System.Runtime.InteropServices;
using System.Text.Json;
using System.Xml.Linq;

namespace VertexBPMN.Application.Import;

public sealed partial class N8nWorkflowImporter
{
	[StructLayout(LayoutKind.Auto)]
	private readonly record struct Point(double X, double Y);
	[StructLayout(LayoutKind.Auto)]
	private readonly record struct Bounds(double X, double Y, double Width, double Height)
	{
		public double Right => X + Width;
		public double Bottom => Y + Height;
		public bool Overlaps(Bounds other) => X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;
	}

	private static Point? Position(JsonElement node)
	{
		const double scale = 0.75;
		if (!node.TryGetProperty("position", out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 2 ||
			value[0].ValueKind != JsonValueKind.Number || !value[0].TryGetDouble(out var x) ||
			value[1].ValueKind != JsonValueKind.Number || !value[1].TryGetDouble(out var y))
		{
			return null;
		}
		x *= scale;
		y *= scale;
		return double.IsFinite(x) && double.IsFinite(y) && x + 1 > x && y + 1 > y ? new(x, y) : null;
	}

	private static XElement CreateDiagram(XElement process, string processId, Dictionary<string, Point?> positions)
	{
		var nodes = process.Elements().Where(e => e.Name != Bpmn + "sequenceFlow").ToArray();
		var bounds = Arrange(nodes, positions);
		var plane = new XElement(BpmnDi + "BPMNPlane", new XAttribute("id", $"{processId}_plane"), new XAttribute("bpmnElement", processId));
		foreach (var (id, box) in bounds)
		{
			plane.Add(new XElement(BpmnDi + "BPMNShape", new XAttribute("id", id + "_di"), new XAttribute("bpmnElement", id),
				new XElement(Dc + "Bounds", new XAttribute("x", box.X), new XAttribute("y", box.Y),
					new XAttribute("width", box.Width), new XAttribute("height", box.Height))));
		}
		var top = bounds.Values.Min(b => b.Y) - 30;
		foreach (var flow in process.Elements(Bpmn + "sequenceFlow"))
		{
			var id = RequiredElementId(flow);
			var from = bounds[(string)flow.Attribute("sourceRef")!];
			var to = bounds[(string)flow.Attribute("targetRef")!];
			var points = Route(from, to, top, bounds);
			plane.Add(new XElement(BpmnDi + "BPMNEdge", new XAttribute("id", id + "_di"), new XAttribute("bpmnElement", id),
				points.Select(p => new XElement(Di + "waypoint", new XAttribute("x", p.X), new XAttribute("y", p.Y)))));
		}
		return new XElement(BpmnDi + "BPMNDiagram", new XAttribute("id", $"{processId}_diagram"), plane);
	}

	private static Dictionary<string, Bounds> Arrange(XElement[] nodes, Dictionary<string, Point?> positions)
	{
		var bounds = new Dictionary<string, Bounds>(StringComparer.Ordinal);
		var positioned = nodes.Where(n => positions.ContainsKey(RequiredElementId(n))).ToArray();
		var usePositions = true;
		foreach (var node in positioned)
		{
			var id = RequiredElementId(node);
			if (positions[id] is not { } location)
			{
				usePositions = false;
				break;
			}
			var box = Measure(node, location);
			if (bounds.Values.Any(box.Overlaps))
			{
				usePositions = false;
				break;
			}
			bounds.Add(id, box);
		}
		if (!usePositions)
		{
			bounds.Clear();
		}
		var nextX = usePositions ? bounds.Values.Max(b => b.Right) + 80 : 120;
		for (var i = 0; i < nodes.Length; i++)
		{
			var node = nodes[i];
			var id = RequiredElementId(node);
			if (bounds.ContainsKey(id))
			{
				continue;
			}
			bounds.Add(id, Measure(node, new(nextX, 120 + (i % 2 * 100))));
			nextX += 180;
		}

		return bounds;
	}

	private static Bounds Measure(XElement node, Point at)
	{
		var type = node.Name.LocalName;
		if (type.EndsWith("Event", StringComparison.Ordinal))
		{
			return new(at.X, at.Y, 36, 36);
		}
		if (type.EndsWith("Gateway", StringComparison.Ordinal))
		{
			return new(at.X, at.Y, 50, 50);
		}
		return new(at.X, at.Y, 100, 80);
	}

	private static List<Point> Route(Bounds from, Bounds to, double top, Dictionary<string, Bounds> obstacles)
	{
		var start = new Point(from.Right, from.Y + (from.Height / 2));
		var end = new Point(to.X, to.Y + (to.Height / 2));
		if (to.X > from.X && start != end)
		{
			return [start, end];
		}

		var left = EscapeUp(new(from.X + (from.Width / 3), from.Y), top, obstacles);
		var right = EscapeUp(new(to.X + (to.Width * 2 / 3), to.Y), top, obstacles);
		right.Reverse();
		foreach (var point in right)
		{
			if (point != left[^1])
			{
				left.Add(point);
			}
		}
		return left;
	}

	private static List<Point> EscapeUp(Point start, double top, Dictionary<string, Bounds> obstacles)
	{
		var path = new List<Point> { start };
		var current = start;
		while (true)
		{
			Bounds? nearest = null;
			foreach (var box in obstacles.Values)
			{
				if (box.X < current.X && current.X < box.Right && box.Bottom <= current.Y &&
					(nearest is null || box.Bottom > nearest.Value.Bottom))
				{
					nearest = box;
				}
			}
			if (nearest is not { } blocker)
			{
				break;
			}
			var atBorder = new Point(current.X, blocker.Bottom);
			if (current != atBorder)
			{
				path.Add(atBorder);
			}
			current = new(current.X - blocker.X <= blocker.Right - current.X ? blocker.X : blocker.Right, blocker.Bottom);
			path.Add(current);
		}
		path.Add(new(current.X, top));
		return path;
	}
}
