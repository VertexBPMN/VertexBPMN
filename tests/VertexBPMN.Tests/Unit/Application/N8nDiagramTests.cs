using System.Text.Json;
using System.Xml.Linq;
using VertexBPMN.Application.Import;

namespace VertexBPMN.Tests.Unit.Application;

public sealed class N8nDiagramTests
{
	private static readonly int[] FirstPosition = [100, 100];
	private static readonly int[][] BackEdgePositions = [[0, 200], [400, 200], [400, 100], [0, 100]];

	[Theory]
	[InlineData("missing")]
	[InlineData("partial")]
	[InlineData("numeric string")]
	[InlineData("extra coordinate")]
	[InlineData("overlap")]
	[InlineData("out of range")]
	public void UnusableGeometryUsesTheOriginalGridForTheWholeWorkflow(string variant)
	{
		object? second = variant switch
		{
			"missing" => null,
			"partial" => new[] { 10 },
			"numeric string" => new[] { "42", "3" },
			"extra coordinate" => new[] { 10, 20, 2 },
			"overlap" => new[] { 103, 104 },
			"out of range" => new[] { 1e290, 3 },
			_ => throw new ArgumentOutOfRangeException(nameof(variant))
		};
		var xml = Diagram([FirstPosition, second]);
		Assert.Equal((120d, 120d), Origin(xml, "n8n_0"));
		Assert.Equal((300d, 220d), Origin(xml, "n8n_1"));
	}

	[Fact]
	public void ScaledNegativeAndFractionalCoordinatesPreserveOrderAndSpacing()
	{
		double[][] positions = [[200, 400], [-100.5, 58.25], [0, -150], [200, 200]];
		var xml = Diagram(positions.Cast<object?>().ToArray());
		for (var i = 0; i < positions.Length; i++)
		{
			Assert.Equal((positions[i][0] * 0.75, positions[i][1] * 0.75), Origin(xml, "n8n_" + i));
			for (var j = 0; j < positions.Length; j++)
			{
				Assert.Equal(Math.Sign(positions[i][0] - positions[j][0]), Math.Sign(Origin(xml, "n8n_" + i).X - Origin(xml, "n8n_" + j).X));
			}
		}
		AssertGeometry(xml);
	}

	[Fact]
	public void BackwardAndSelfEdgesAvoidInterveningShapes()
	{
		var xml = Diagram(BackEdgePositions, includeBackEdges: true);
		AssertGeometry(xml);
		foreach (var id in new[] { "flow_1", "flow_2" })
		{
			var points = xml.Descendants().Single(e => e.Name.LocalName == "BPMNEdge" && (string?)e.Attribute("bpmnElement") == id)
				.Elements().Select(Coordinate).ToArray();
			Assert.True(points.Length >= 4);
			Assert.True(points.Min(p => p.Y) < 75);
			foreach (var (a, b) in points.Zip(points.Skip(1)))
			{
				var vertical = Math.Abs(a.X - b.X) < 1e-10;
				var horizontal = Math.Abs(a.Y - b.Y) < 1e-10;
				Assert.True(vertical || horizontal);
				foreach (var bounds in xml.Descendants().Where(e => e.Name.LocalName == "Bounds"))
				{
					var (x, y) = Coordinate(bounds);
					var right = x + (double)bounds.Attribute("width")!;
					var bottom = y + (double)bounds.Attribute("height")!;
					Assert.False(vertical && a.X > x && a.X < right && Math.Min(a.Y, b.Y) < bottom && Math.Max(a.Y, b.Y) > y);
					Assert.False(horizontal && a.Y > y && a.Y < bottom && Math.Min(a.X, b.X) < right && Math.Max(a.X, b.X) > x);
				}
			}
		}
	}

	internal static void AssertGeometry(XDocument xml)
	{
		var process = xml.Descendants().Single(e => e.Name.LocalName == "process");
		var shapes = xml.Descendants().Where(e => e.Name.LocalName == "BPMNShape").ToDictionary(e => (string)e.Attribute("bpmnElement")!, e => e.Elements().Single(), StringComparer.Ordinal);
		var edges = xml.Descendants().Where(e => e.Name.LocalName == "BPMNEdge").ToDictionary(e => (string)e.Attribute("bpmnElement")!, StringComparer.Ordinal);
		Assert.Equal(process.Elements().Count(), shapes.Count + edges.Count);
		foreach (var node in process.Elements())
		{
			var id = (string)node.Attribute("id")!;
			if (node.Name.LocalName == "sequenceFlow")
			{
				var points = edges[id].Elements().Select(Coordinate).ToArray();
				Assert.True(points.Length >= 2);
				Assert.All(points.Zip(points.Skip(1)), pair => Assert.NotEqual(pair.First, pair.Second));
			}
			else
			{
				Assert.True((double)shapes[id].Attribute("width")! > 0 && (double)shapes[id].Attribute("height")! > 0);
			}
		}
		var rectangles = shapes.Values.ToArray();
		for (var i = 0; i < rectangles.Length; i++)
		{
			var first = rectangles[i];
			var (x, y) = Coordinate(first);
			foreach (var second in rectangles.Skip(i + 1))
			{
				var (u, v) = Coordinate(second);
				Assert.False(x < u + (double)second.Attribute("width")! && u < x + (double)first.Attribute("width")! &&
					y < v + (double)second.Attribute("height")! && v < y + (double)first.Attribute("height")!);
			}
		}
	}

	private static XDocument Diagram(object?[] positions, bool includeBackEdges = false)
	{
		var nodes = positions.Select((p, i) => new { name = i.ToString(System.Globalization.CultureInfo.InvariantCulture), type = "n8n-nodes-base.noOp", position = p });
		var connections = new Dictionary<string, object>(StringComparer.Ordinal);
		if (includeBackEdges)
		{
			connections["1"] = new { main = new[] { new[] { new { node = "0" }, new { node = "1" } } } };
		}
		return XDocument.Parse(new N8nWorkflowImporter().Import(JsonSerializer.Serialize(new { nodes, connections })).BpmnXml);
	}

	private static (double X, double Y) Origin(XDocument xml, string id) =>
		Coordinate(xml.Descendants().Single(e => e.Name.LocalName == "BPMNShape" && (string?)e.Attribute("bpmnElement") == id).Elements().Single());

	private static (double X, double Y) Coordinate(XElement e) => ((double)e.Attribute("x")!, (double)e.Attribute("y")!);
}
