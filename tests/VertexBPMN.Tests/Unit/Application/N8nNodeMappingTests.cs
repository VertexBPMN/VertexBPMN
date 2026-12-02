using System.Text.Json;
using System.Xml.Linq;
using Moq;
using VertexBPMN.Application.Import;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Domain.Model.Bpmn;
using VertexBPMN.Engine.Parsing;

namespace VertexBPMN.Tests.Unit.Application;

public sealed class N8nNodeMappingTests
{
	[Theory]
	[InlineData("manualTrigger", "{}", "startEvent", "N8N_MANUAL_START")]
	[InlineData("manualTrigger", """{"unexpected":true}""", "serviceTask", "N8N_NODE_SETTINGS")]
	[InlineData("noOp", "{}", "intermediateThrowEvent", "N8N_NOOP")]
	[InlineData("noOp", """{"unexpected":true}""", "serviceTask", "N8N_NODE_SETTINGS")]
	[InlineData("scheduleTrigger", """{"rule":{"interval":[{"field":"months","monthsInterval":2,"triggerAtDayOfMonth":1}]}}""", "startEvent", "N8N_SCHEDULE_REVIEW", "monthsInterval=2")]
	[InlineData("scheduleTrigger", """{"rule":{"interval":[{"field":"cronExpression","expression":"0 9 * * *"}]}}""", "startEvent", "N8N_SCHEDULE_REVIEW", "0 9 * * *")]
	[InlineData("cron", """{"triggerTimes":{"item":[{"mode":"everyDay","hour":9,"minute":15}]}}""", "startEvent", "N8N_SCHEDULE_REVIEW", "hour=9")]
	[InlineData("cron", """{"triggerTimes":{"item":[{"mode":"custom","cronExpression":"PRIVATE_VALUE"}]}}""", "startEvent", "N8N_SCHEDULE_REVIEW", "(unmapped)")]
	[InlineData("interval", """{"unit":"hours","interval":2}""", "startEvent", "N8N_SCHEDULE_REVIEW", "R/PT2H")]
	[InlineData("interval", """{"unit":"minutes","interval":0}""", "startEvent", "N8N_SCHEDULE_REVIEW", "interval=0")]
	[InlineData("wait", """{"amount":30,"unit":"seconds"}""", "intermediateCatchEvent", "N8N_WAIT_DURATION", "PT30S")]
	[InlineData("wait", """{"amount":1.5,"unit":"minutes"}""", "intermediateCatchEvent", "N8N_WAIT_DURATION", "PT1M30S")]
	[InlineData("wait", """{"amount":2,"unit":"hours"}""", "intermediateCatchEvent", "N8N_WAIT_DURATION", "PT2H")]
	[InlineData("wait", """{"amount":3,"unit":"days"}""", "intermediateCatchEvent", "N8N_WAIT_DURATION", "P3D")]
	[InlineData("wait", """{"resume":"webhook"}""", "userTask", "N8N_WAIT_REVIEW")]
	[InlineData("wait", """{"resume":"specificTime","dateTime":"PRIVATE_VALUE"}""", "userTask", "N8N_WAIT_REVIEW")]
	[InlineData("merge", """{"mode":"combine"}""", "parallelGateway", "N8N_MERGE_REVIEW")]
	[InlineData("merge", """{"mode":"append"}""", "parallelGateway", "N8N_MERGE_REVIEW")]
	[InlineData("set", """{"assignments":{"assignments":[{"name":"status","value":"PRIVATE_VALUE"}]}}""", "serviceTask", "N8N_SET_FIELDS", "Fields: status")]
	[InlineData("set", """{"values":{"string":[{"name":"region","value":"PRIVATE_VALUE"}]}}""", "serviceTask", "N8N_SET_FIELDS", "Fields: region")]
	[InlineData("executeWorkflow", """{"workflowId":"missing"}""", "callActivity", "N8N_CALL_UNRESOLVED")]
	[InlineData("executeWorkflow", """{"source":"url","workflowUrl":"PRIVATE_VALUE"}""", "callActivity", "N8N_CALL_UNRESOLVED")]
	[InlineData("respondToWebhook", "{}", "serviceTask", "N8N_WEBHOOK_RESPONSE")]
	[InlineData("respondToWebhook", """{"responseBody":"PRIVATE_VALUE"}""", "serviceTask", "N8N_WEBHOOK_RESPONSE")]
	[InlineData("code", "{}", "serviceTask", "N8N_CODE_UNSUPPORTED")]
	[InlineData("code", """{"jsCode":"PRIVATE_VALUE"}""", "serviceTask", "N8N_CODE_UNSUPPORTED")]
	[InlineData("splitInBatches", """{"batchSize":2}""", "serviceTask", "N8N_BATCH_UNSUPPORTED")]
	[InlineData("splitInBatches", """{"options":{"reset":true}}""", "serviceTask", "N8N_BATCH_UNSUPPORTED")]
	[InlineData("errorTrigger", "{}", "serviceTask", "N8N_ERROR_TRIGGER_UNSUPPORTED")]
	[InlineData("errorTrigger", """{"extra":"PRIVATE_VALUE"}""", "serviceTask", "N8N_ERROR_TRIGGER_UNSUPPORTED")]
	[InlineData("switch", """{"mode":"expression","output":"PRIVATE_VALUE"}""", "exclusiveGateway", "N8N_SWITCH_UNTRANSLATABLE")]
	[InlineData("switch", """{"mode":"rules","rules":{"values":[]}}""", "exclusiveGateway", "N8N_SWITCH_UNTRANSLATABLE")]
	public async Task MapsDocumentedNodeAndValidatesModel(string type, string parameters, string element, string code, string? detail = null)
	{
		var result = new N8nWorkflowImporter().Import(SingleNode(type, parameters));
		var entry = Assert.Single(result.Report);
		Assert.Equal(code, entry.Code);
		var xml = XDocument.Parse(result.BpmnXml);
		Assert.Equal(element, xml.Descendants().Single(e => (string?)e.Attribute("id") == "n8n_step").Name.LocalName);
		var output = result.BpmnXml + entry.Message;
		Assert.DoesNotContain("PRIVATE_VALUE", output, StringComparison.Ordinal);
		if (detail is not null)
		{
			Assert.Contains(detail, output, StringComparison.Ordinal);
		}
		var model = await new BpmnParser().ParseAsync(result.BpmnXml, TestContext.Current.CancellationToken);
		Assert.DoesNotContain(BpmnDeploymentValidator.Validate(model), d => d.Severity == ValidationSeverity.Error);
	}

	[Theory]
	[InlineData("tenant-a", "child", "N8N_CALL_RESOLVED")]
	[InlineData("tenant-b", "child", "N8N_CALL_UNRESOLVED")]
	[InlineData("tenant-a", "other", "N8N_CALL_UNRESOLVED")]
	public async Task OnlyVerifiedTenantAndExactKeyResolveCall(string storedTenant, string key, string code)
	{
		var ct = TestContext.Current.CancellationToken;
		var repository = new Mock<IRepositoryService>(MockBehavior.Strict);
		repository.Setup(r => r.GetLatestByKeyAsync("child", "tenant-a", ct)).ReturnsAsync(new ProcessDefinition { TenantId = storedTenant, Key = key });
		var workflow = SingleNode("executeWorkflow", """{"source":"database","workflowId":{"__rl":true,"value":"child","mode":"list","cachedResultName":"PRIVATE_VALUE"}}""");
		var result = await new N8nWorkflowImporter().ImportAsync(workflow, [], "tenant-a", repository.Object, ct);
		Assert.Equal(code, Assert.Single(result.Report).Code);
		Assert.Equal(code == "N8N_CALL_RESOLVED" ? "child" : null,
			(string?)XDocument.Parse(result.BpmnXml).Descendants().Single(e => e.Name.LocalName == "callActivity").Attribute("calledElement"));
		repository.VerifyAll();
	}

	[Theory]
	[InlineData("none", "switchend_")]
	[InlineData("extra", "switchend_")]
	[InlineData("0", "n8n_hit")]
	public async Task DisconnectedSwitchOutputsAndFallbackRemainDistinct(string fallback, string expectedTarget)
	{
		var workflow = """
			{"nodes":[{"name":"route","type":"n8n-nodes-base.switch","typeVersion":3.2,
			"parameters":{"options":{"fallbackOutput":FALLBACK,"ignoreCase":false},"rules":{"values":[
			{"conditions":{"combinator":"and","conditions":[{"leftValue":"={{ $json.x }}","rightValue":true,"operator":{"type":"boolean","operation":"equals"}}]}},
			{"conditions":{"combinator":"and","conditions":[{"leftValue":"={{ $json.y }}","rightValue":true,"operator":{"type":"boolean","operation":"equals"}}]}}]}}},
			{"name":"hit","type":"n8n-nodes-base.noOp"}],"connections":{"route":{"main":[[{"node":"hit"}]]}}}
			""".Replace("FALLBACK", fallback == "0" ? "0" : JsonSerializer.Serialize(fallback), StringComparison.Ordinal);
		var result = new N8nWorkflowImporter().Import(workflow);
		Assert.Equal("N8N_SWITCH_TRANSLATED", result.Report.Single(r => r.NodeName == "route").Code);
		var xml = XDocument.Parse(result.BpmnXml);
		var gateway = xml.Descendants().Single(e => e.Name.LocalName == "exclusiveGateway");
		var flow = xml.Descendants().Single(e => (string?)e.Attribute("id") == (string?)gateway.Attribute("default"));
		Assert.StartsWith(expectedTarget, (string?)flow.Attribute("targetRef"), StringComparison.Ordinal);
		Assert.Equal(2, xml.Descendants().Count(e => e.Name.LocalName == "conditionExpression"));
		var model = await new BpmnParser().ParseAsync(result.BpmnXml, TestContext.Current.CancellationToken);
		Assert.Empty(BpmnDeploymentValidator.Validate(model));
	}

	[Theory]
	[InlineData("{}", 1, "PT1H")]
	[InlineData("{}", 1.1, "PT5S")]
	[InlineData("""{"amount":-1,"unit":"days"}""", 1, null)]
	[InlineData("""{"amount":"dynamic","unit":"hours"}""", 1, null)]
	[InlineData("""{"amount":1,"unit":"weeks"}""", 1.1, null)]
	[InlineData("""{"amount":99999999999,"unit":"days"}""", 1.1, null)]
	[InlineData("""{"amount":0.00001,"unit":"seconds"}""", 1.1, null)]
	public void WaitHandlesVersionDefaultsAndRepresentableIntervals(string parameters, double typeVersion, string? duration)
	{
		var workflow = JsonSerializer.Serialize(new { nodes = new[] { new { name = "step", type = "n8n-nodes-base.wait", typeVersion, parameters = JsonSerializer.Deserialize<JsonElement>(parameters) } } });
		var result = new N8nWorkflowImporter().Import(workflow);
		Assert.Equal(duration, XDocument.Parse(result.BpmnXml).Descendants().FirstOrDefault(e => e.Name.LocalName == "timeDuration")?.Value);
		Assert.Equal(duration is null ? "N8N_WAIT_REVIEW" : "N8N_WAIT_DURATION", Assert.Single(result.Report).Code);
	}

	private static string SingleNode(string type, string parameters) =>
		JsonSerializer.Serialize(new { nodes = new[] { new { name = "step", type = "n8n-nodes-base." + type, parameters = JsonSerializer.Deserialize<JsonElement>(parameters) } } });
}
