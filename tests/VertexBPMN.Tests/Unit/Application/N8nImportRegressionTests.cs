using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using VertexBPMN.Application.Import;
using VertexBPMN.Engine.Execution;

namespace VertexBPMN.Tests.Unit.Application;

public sealed class N8nImportRegressionTests
{
	private static readonly XNamespace Bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";

	[Theory]
	[InlineData("n8n-nodes-base.respondToWebhook", N8nImportDisposition.NeedsReview)]
	[InlineData("n8n-nodes-base.httpRequestTool", N8nImportDisposition.Unsupported)]
	[InlineData("community.webhook", N8nImportDisposition.Unsupported)]
	[InlineData("community.if", N8nImportDisposition.Unsupported)]
	[InlineData("tool.n8n-nodes-base.httpRequest", N8nImportDisposition.Unsupported)]
	[InlineData("n8n-nodes-base.Webhook", N8nImportDisposition.Unsupported)]
	[InlineData("n8n-nodes-base.webhook", N8nImportDisposition.NeedsReview)]
	public void IncomingConnectionsCannotCreateStartEvents(string type, N8nImportDisposition disposition)
	{
		var workflow = JsonSerializer.Serialize(new
		{
			nodes = new[] { new { name = "start", type = "n8n-nodes-base.webhook" }, new { name = "target", type } },
			connections = new { start = new { main = new[] { new[] { new { node = "target" } } } } }
		});
		var result = new N8nWorkflowImporter().Import(workflow);
		Assert.Equal(disposition, result.Report.Single(r => r.NodeName == "target").Disposition);
		var xml = XDocument.Parse(result.BpmnXml);
		var startId = (string)Assert.Single(xml.Descendants(Bpmn + "startEvent")).Attribute("id")!;
		Assert.DoesNotContain(xml.Descendants(Bpmn + "sequenceFlow"), f => (string?)f.Attribute("targetRef") == startId);
		Assert.All(result.Report, r => Assert.False(string.IsNullOrEmpty(r.Code)));
	}

	[Theory]
	[InlineData("A-B", "A B")]
	[InlineData("Check", "check")]
	[InlineData("B😀", "B__")]
	[InlineData("", "workflow")]
	[InlineData("A_di", "A")]
	[InlineData("flow_X", "X")]
	public void AllXmlIdsIncludingDiagramAndSyntheticIdsAreStable(string first, string second)
	{
		var workflow = JsonSerializer.Serialize(new
		{
			name = first,
			nodes = new[] { new { name = first, type = "test" }, new { name = second, type = "test" } }
		});
		var importer = new N8nWorkflowImporter();
		var xml = importer.Import(workflow).BpmnXml;
		Assert.Equal(xml, importer.Import(workflow).BpmnXml);
		var ids = XDocument.Parse(xml).Descendants().Attributes("id").Select(a => XmlConvert.VerifyNCName(a.Value)).ToArray();
		Assert.Equal(ids.Length, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
	}

	public static TheoryData<bool, int, string> Conditions()
	{
		var data = new TheoryData<bool, int, string>();
		foreach (var modern in new[] { false, true })
		{
			foreach (var count in new[] { 1, 2, 3 })
			{
				data.Add(modern, count, "and");
				data.Add(modern, count, "or");
			}
		}
		return data;
	}

	[Theory]
	[MemberData(nameof(Conditions))]
	public void EverySupportedConditionParticipates(bool modern, int count, string combinator)
	{
		var test = ImportConditions(modern, count, combinator, false);
		Assert.Equal(N8nImportDisposition.Migrated, test.Report.Single(r => r.NodeName == "check").Disposition);
		var expression = XDocument.Parse(test.BpmnXml).Descendants(Bpmn + "conditionExpression").Single().Value;
		Assert.Equal(count + 1, expression.Split("\"yes\"", StringSplitOptions.None).Length);
		Assert.Equal(count, expression.Split(combinator == "and" ? ") && (" : ") || (", StringSplitOptions.None).Length);
		for (var mask = 0; mask < 1 << count; mask++)
		{
			var variables = Enumerable.Range(1, count).ToDictionary(i => $"field{i}",
				i => (object)((mask & (1 << (i - 1))) == 0 ? "no" : "yes"), StringComparer.Ordinal);
			var expected = combinator == "and" ? mask == (1 << count) - 1 : mask != 0;
			Assert.Equal(expected, BpmnConditionEvaluator.Evaluate(expression, variables));
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void UnsupportedTermInvalidatesWholeFilter(bool modern)
	{
		var result = ImportConditions(modern, 2, "and", true);
		Assert.Equal("N8N_IF_UNTRANSLATABLE", result.Report.Single(r => r.NodeName == "check").Code);
		Assert.Empty(XDocument.Parse(result.BpmnXml).Descendants(Bpmn + "conditionExpression"));
	}

	private static N8nImportResult ImportConditions(bool modern, int count, string combinator, bool invalid, string literal = "yes")
	{
		var terms = Enumerable.Range(1, count).Select(i =>
		{
			var path = i % 2 == 0 ? "={{ $json['field" + i + "'] }}" : "={{ $json.field" + i + " }}";
			var modernOp = invalid && i == count ? "regex" : "equals";
			var legacyOp = invalid && i == count ? "equals" : "equal";
			object term = modern
				? new { leftValue = path, rightValue = literal, @operator = new { type = "string", operation = modernOp } }
				: new { value1 = path, value2 = literal, operation = legacyOp };
			return term;
		}).ToArray();
		var combineOperation = combinator == "and" ? "all" : "any";
		object parameters = modern ? new { conditions = new { combinator, conditions = terms } }
			: new { combineOperation, conditions = new { @string = terms } };
		return ImportFilter(parameters, modern ? 2 : 1);
	}

	private static N8nImportResult ImportFilter(object parameters, int typeVersion)
	{
		var workflow = new
		{
			nodes = new object[] { new { name = "check", type = "n8n-nodes-base.if", typeVersion, parameters },
				new { name = "yes", type = "test" }, new { name = "no", type = "test" } },
			connections = new { check = new { main = new[] { new[] { new { node = "yes" } }, new[] { new { node = "no" } } } } }
		};
		return new N8nWorkflowImporter().Import(JsonSerializer.Serialize(workflow));
	}

	[Fact]
	public void StrictModernStringFilterHandlesMissingOrNullAndRejectsOtherTypes()
	{
		var result = ImportConditions(true, 1, "and", false, string.Empty);
		var expression = XDocument.Parse(result.BpmnXml).Descendants(Bpmn + "conditionExpression").Single().Value;
		var vars = new Dictionary<string, object>(StringComparer.Ordinal);
		Assert.True(BpmnConditionEvaluator.Evaluate(expression, vars));
		vars["field1"] = JsonSerializer.SerializeToElement<object?>(null);
		Assert.True(BpmnConditionEvaluator.Evaluate(expression, vars));
		vars["field1"] = 1;
		Assert.Throws<InvalidOperationException>(() => BpmnConditionEvaluator.Evaluate(expression, vars));
	}

	[Theory]
	[InlineData("larger", 3, 2, true)]
	[InlineData("smaller", 3, 2, false)]
	[InlineData("largerEqual", 2, 2, true)]
	[InlineData("smallerEqual", 2, 2, true)]
	[InlineData("notEqual", 2, 3, true)]
	public void LegacyNumericOperatorPreservesComparison(string operation, int actual, int limit, bool expected)
	{
		var parameters = new { conditions = new { number = new[] { new { value1 = "={{ $json.amount }}", operation, value2 = limit } } } };
		var result = ImportFilter(parameters, 1);
		Assert.Equal("N8N_IF_TRANSLATED", result.Report.Single(r => r.NodeName == "check").Code);
		var expression = XDocument.Parse(result.BpmnXml).Descendants(Bpmn + "conditionExpression").Single().Value;
		Assert.Equal(expected, BpmnConditionEvaluator.Evaluate(expression, new Dictionary<string, object>(StringComparer.Ordinal) { ["amount"] = actual }));
	}

	[Theory]
	[InlineData("""{"conditions":{"string":42}}""", 1)]
	[InlineData("""{"conditions":{"string":[{"value1":"missing"}]}}""", 1)]
	[InlineData("""{"conditions":{"dateTime":[]}}""", 1)]
	[InlineData("""{"conditions":{"string":[]}, "looseTypeValidation":true}""", 1)]
	[InlineData("""{"conditions":{"conditions":[],"combinator":"and","options":{"caseSensitive":false}}}""", 2)]
	[InlineData("""{"conditions":{"conditions":false,"combinator":"and"}}""", 2)]
	[InlineData("""{"conditions":{"string":[{"value1":"={{ $json.constructor }}","operation":"equal","value2":"x"}]}}""", 1)]
	[InlineData("""{"conditions":{"number":[{"value1":"={{ $json.a() }}","operation":"equal","value2":42}]}}""", 1)]
	public void UnknownOrMalformedFilterRequiresReview(string json, int version)
	{
		var result = ImportFilter(JsonSerializer.Deserialize<JsonElement>(json), version);
		Assert.Equal("N8N_IF_UNTRANSLATABLE", result.Report.Single(r => r.NodeName == "check").Code);
		Assert.Empty(XDocument.Parse(result.BpmnXml).Descendants(Bpmn + "conditionExpression"));
	}

	[Fact]
	public void LiteralTextSurvivesLegacyOperatorNormalization()
	{
		const string expected = "and = or";
		var result = ImportConditions(true, 1, "and", false, expected);
		var expression = XDocument.Parse(result.BpmnXml).Descendants(Bpmn + "conditionExpression").Single().Value;
		Assert.True(BpmnConditionEvaluator.Evaluate(expression, new Dictionary<string, object>(StringComparer.Ordinal) { ["field1"] = expected }));
	}

	[Fact]
	public void DuplicatePropertiesNeverEchoInputThroughImporterExceptions()
	{
		var canary = Guid.NewGuid().ToString("N");
		var workflow = $$"""{"{{canary}}":0,"{{canary}}":1,"nodes":[]}""";
		var error = Assert.Throws<JsonException>(() => new N8nWorkflowImporter().Import(workflow));
		Assert.False(error.ToString().Contains(canary, StringComparison.Ordinal), "Invalid JSON exposed property names.");
	}

	[Theory]
	[InlineData("ai_tool", 1)]
	[InlineData("error", 2)]
	public void EachNonMainConnectionGetsADiagnostic(string port, int count)
	{
		var targets = Enumerable.Repeat(new { node = "next" }, count).ToArray();
		var workflow = new
		{
			nodes = new[] { new { name = "from", type = "test" }, new { name = "next", type = "test" } },
			connections = new { from = new Dictionary<string, object>(StringComparer.Ordinal) { [port] = new[] { targets } } }
		};
		var result = new N8nWorkflowImporter().Import(JsonSerializer.Serialize(workflow));
		Assert.Equal(count, result.Report.Count(r => r.Code == "N8N_CONNECTION_UNMAPPED"));
	}
}
