using System.Xml.Linq;
using VertexBPMN.Engine.Modeling;

namespace VertexBPMN.Tests.Modeling;

public sealed class ProcessModelEditorTests
{
	private const string Source = """
		<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:vertex="urn:fixture:vertex">
		  <process id="p"><startEvent id="s"/><userTask id="u"><extensionElements><vertex:future mode="keep"><vertex:value>text</vertex:value></vertex:future></extensionElements></userTask>
		  <endEvent id="e"/><sequenceFlow id="f" sourceRef="s" targetRef="u"/><sequenceFlow id="finish" sourceRef="u" targetRef="e"/></process>
		</definitions>
		""";

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	[InlineData(5)]
	[InlineData(6)]
	[InlineData(7)]
	[InlineData(8)]
	public void InvalidOperationsRollBackTheEntireBatch(int fixture)
	{
		ModelOperation invalid = fixture switch
		{
			0 => new ModelOperation.AddTask("u", "p", "duplicate"),
			1 => new ModelOperation.AddTask("another", "unknown", "no scope"),
			2 => new ModelOperation.AddTask("another", "p", "wrong type", "scriptTask"),
			3 => new ModelOperation.ConnectElements("edge", "missing", "e"),
			4 => new ModelOperation.ConnectElements("edge", "s", "missing"),
			5 => new ModelOperation.CreateGateway("gate", "p", "complexGateway"),
			6 => new ModelOperation.UpdateCondition("missing", "true"),
			7 => new ModelOperation.UpdateCondition("u", "true"),
			_ => new ModelOperation.UpdateCondition("f", " ")
		};
		var (result, diff) = Preview([new ModelOperation.AddTask("new", "p", "Prüfen"), invalid]);
		Assert.Single(result.Diagnostics);
		Assert.Equal(Source, result.Xml);
		Assert.Empty(diff.Added);
		Assert.Empty(diff.Removed);
		Assert.Empty(diff.Changed);
	}

	[Fact]
	public void OperationsPreserveAllExistingIdsAndUnknownExtensions()
	{
		var operations = new ModelOperation[]
		{
			new ModelOperation.AddTask("new", "p", "Prüfen"),
			new ModelOperation.CreateGateway("g", "p", "exclusiveGateway"),
			new ModelOperation.ConnectElements("edge", "new", "g"),
			new ModelOperation.UpdateCondition("finish", "amount > 1000")
		};
		var (result, diff) = Preview(operations);
		Assert.Empty(result.Diagnostics);
		var before = XDocument.Parse(Source);
		var after = XDocument.Parse(result.Xml);
		var originalIds = before.Descendants().Attributes("id").Select(a => a.Value);
		var currentIds = after.Descendants().Attributes("id").Select(a => a.Value);
		Assert.Empty(originalIds.Except(currentIds, StringComparer.Ordinal));
		XNamespace vertex = "urn:fixture:vertex";
		Assert.True(XNode.DeepEquals(before.Descendants(vertex + "future").Single(), after.Descendants(vertex + "future").Single()));
		Assert.Equal(["edge", "g", "new"], diff.Added);
		Assert.Empty(diff.Removed);
		Assert.Equal(["finish"], diff.Changed);
	}

	[Theory]
	[InlineData("<a id='a'/>", "<a id='a'/>", "", "", "")]
	[InlineData("<a id='a'/>", "<a id='a'><b id='b'/></a>", "b", "", "")]
	[InlineData("<a id='a'><b id='b'/></a>", "<a id='a'/>", "", "b", "")]
	[InlineData("<a id='a' n='1'/>", "<a id='a' n='2'/>", "", "", "a")]
	[InlineData("<a id='a'><x>1</x></a>", "<a id='a'><x>2</x></a>", "", "", "a")]
	[InlineData("<r><a id='a'><b id='b'/></a><c id='c'/></r>", "<r><a id='a'/><c id='c'><b id='b'/></c></r>", "", "", "b")]
	[InlineData("<a id='a'><b id='old'/></a>", "<a id='a'><b id='new'/></a>", "new", "old", "")]
	[InlineData("<r><a id='a'/></r>", "<r><c id='c'/><b id='b'/></r>", "b,c", "a", "")]
	public void DiffsReportOnlyTheAffectedIds(string before, string after, string added, string removed, string changed)
	{
		var result = ModelElementDiff.Compare(XDocument.Parse(before), XDocument.Parse(after));
		Assert.Equal(added, string.Join(',', result.Added));
		Assert.Equal(removed, string.Join(',', result.Removed));
		Assert.Equal(changed, string.Join(',', result.Changed));
	}

	private static (ModelingXmlResult, ModelElementDiff) Preview(IReadOnlyList<ModelOperation> operations) =>
		new ProcessModelEditor(new()).Preview(Source, operations, TestContext.Current.CancellationToken);

	[Fact]
	public void NoChangesReturnTheExactInput()
	{
		var (result, diff) = Preview([]);
		Assert.Empty(result.Diagnostics);
		Assert.Equal(Source, result.Xml);
		Assert.Empty(diff.Changed);
	}

	[Fact]
	public void ConnectingAnEndToAStartIsRejected()
	{
		var (result, _) = Preview([new ModelOperation.ConnectElements("back", "e", "s")]);
		Assert.Equal("MODEL-EVENT-DIRECTION", Assert.Single(result.Diagnostics).Code);
		Assert.Equal(Source, result.Xml);
	}

	[Theory]
	[InlineData("not an id", "Text")]
	[InlineData("ok", "control\u0001")]
	public void MalformedOperationDataDoesNotEscapeAsAnException(string id, string name)
	{
		var (result, _) = Preview([new ModelOperation.AddTask(id, "p", name)]);
		Assert.Equal("EDIT-ID", Assert.Single(result.Diagnostics).Code);
		Assert.Equal(Source, result.Xml);
	}

	[Fact]
	public void SizeLimitAlsoAppliesToOperationText()
	{
		var (result, _) = Preview([new ModelOperation.AddTask("new", "p", new string('a', 512 * 1024))]);
		Assert.Equal("EDIT-LIMIT", Assert.Single(result.Diagnostics).Code);
		Assert.Equal(Source, result.Xml);
	}

	[Fact]
	public void ExistingConditionKeepsItsAttributesAndReferencesAreExtended()
	{
		var source = Source.Replace("""<startEvent id="s"/>""", """<startEvent id="s"><outgoing>f</outgoing></startEvent>""", StringComparison.Ordinal)
			.Replace("""<endEvent id="e"/>""", """<endEvent id="e"><incoming>finish</incoming></endEvent>""", StringComparison.Ordinal)
			.Replace("""targetRef="e"/>""", """targetRef="e"><conditionExpression language="feel">false</conditionExpression></sequenceFlow>""", StringComparison.Ordinal);
		var (result, diff) = new ProcessModelEditor(new()).Preview(source,
			[new ModelOperation.UpdateCondition("finish", "true"), new ModelOperation.ConnectElements("extra", "s", "e")], TestContext.Current.CancellationToken);
		Assert.Empty(result.Diagnostics);
		Assert.Equal(["extra"], diff.Added);
		Assert.Equal(["e", "finish", "s"], diff.Changed);
		var condition = XDocument.Parse(result.Xml).Descendants().Single(e => e.Name.LocalName == "conditionExpression");
		Assert.Equal("feel", (string?)condition.Attribute("language"));
		Assert.Equal("true", condition.Value);
	}

	[Theory]
	[InlineData("<x", "MODEL-XML-SYNTAX")]
	[InlineData("<p id='same'><x id='same'/></p>", "MODEL-ID-DUPLICATE")]
	public void InvalidInputProducesAnAtomicError(string xml, string code)
	{
		var (result, _) = new ProcessModelEditor(new()).Preview(xml, [], TestContext.Current.CancellationToken);
		Assert.Equal(code, Assert.Single(result.Diagnostics).Code);
		Assert.Equal(xml, result.Xml);
	}
}
