using VertexBPMN.Application.Import;
using VertexBPMN.Domain.Interfaces;

namespace VertexBPMN.Tests.Unit.Application;

public sealed class N8nWorkflowImporterTests
{
	[Theory]
	[InlineData("""{"url":"={{ $json.url }}"}""")]
	[InlineData("""{"url":"https://example.test/resource","sendHeaders":true}""")]
	[InlineData("""{"url":"https://example.test/resource","method":false}""")]
	public void UnmappedHttpSettingsRequireAttentionBeforeExecution(string parameters)
	{
		var workflow = """{"nodes":[{"name":"Request","type":"n8n-nodes-base.httpRequest","parameters":PARAMETERS}]}"""
			.Replace("PARAMETERS", parameters, StringComparison.Ordinal);
		var imported = new N8nWorkflowImporter().Import(workflow, []);
		Assert.Equal(N8nImportDisposition.NeedsReview, Assert.Single(imported.Report).Disposition);
		Assert.DoesNotContain("bindingVersion=", imported.BpmnXml, StringComparison.Ordinal);
	}

	[Fact]
	public void Import_DoesNotCreateCredentialReference_WhenTenantHasNoUniqueMatch()
	{
		const string workflow = """
        { "nodes": [
          { "name": "Request", "type": "n8n-nodes-base.httpRequest", "credentials": { "httpBasicAuth": { "id": "legacy-id" } } }
        ] }
        """;

		var result = new N8nWorkflowImporter().Import(workflow, []);

		Assert.DoesNotContain("credentialRef", result.BpmnXml, StringComparison.Ordinal);
		Assert.Contains(result.Report, item => item.Disposition == N8nImportDisposition.NeedsReview && item.Message.Contains("No credential reference", StringComparison.Ordinal));
	}

	[Fact]
	public void Import_MapsWebhookHttpIfAndReportsUnsupportedNodes()
	{
		const string workflow = """
        { "name": "Webhook flow", "nodes": [
          { "name": "Webhook", "type": "n8n-nodes-base.webhook" },
          { "name": "Request", "type": "n8n-nodes-base.httpRequest", "credentials": { "httpBasicAuth": { "id": "vertex-http", "name": "HTTP Basic" } } },
          { "name": "Check", "type": "n8n-nodes-base.if", "parameters": { "conditions": { "string": [{ "value1": "={{ $json.status }}", "operation": "equal", "value2": "approved" }] } } },
          { "name": "Unknown", "type": "n8n-nodes-base.code" }
        ], "connections": {
          "Webhook": { "main": [[{ "node": "Request" }]] },
          "Request": { "main": [[{ "node": "Check" }]] },
          "Check": { "main": [[{ "node": "Unknown" }], [{ "node": "Request" }]] }
        } }
        """;

		var credentials = new[] { new CredentialMetadata("vertex-http", "default", "HTTP Basic", "httpBasicAuth", null, [], DateTime.UtcNow, DateTime.UtcNow, null) };
		var result = new N8nWorkflowImporter().Import(workflow, credentials);

		Assert.Contains("message start", result.Report[0].Message, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("vertex:connector=\"http\"", result.BpmnXml, StringComparison.Ordinal);
		Assert.Contains("vertex:credentialRef=\"vertex-http\"", result.BpmnXml, StringComparison.Ordinal);
		Assert.Contains("exclusiveGateway", result.BpmnXml, StringComparison.Ordinal);
		Assert.Equal("(this?.[\"status\"] === \"approved\")",
			System.Xml.Linq.XDocument.Parse(result.BpmnXml).Descendants().Single(e => e.Name.LocalName == "conditionExpression").Value);
		Assert.Contains("default=\"flow_", result.BpmnXml, StringComparison.Ordinal);
		Assert.Contains(result.Report, item => item.Disposition == N8nImportDisposition.Migrated && item.NodeName == "Check");
		Assert.Contains(result.Report, item => item.Disposition == N8nImportDisposition.Unsupported);
		Assert.Contains("sequenceFlow", result.BpmnXml, StringComparison.Ordinal);
		Assert.Contains("BPMNDiagram", result.BpmnXml, StringComparison.Ordinal);
		Assert.Contains("BPMNShape", result.BpmnXml, StringComparison.Ordinal);
		Assert.Contains("BPMNEdge", result.BpmnXml, StringComparison.Ordinal);
	}
}
