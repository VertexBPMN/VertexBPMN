#:property PublishAot=false
#:project ../../../../src/VertexBPMN.Application/VertexBPMN.Application.csproj
using System.Xml.Linq;
using VertexBPMN.Application.Import;

// Historical characterization for b4a2b692. Run against that revision.
var importer = new N8nWorkflowImporter();
XNamespace bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
var response = importer.Import("""
    {"nodes":[{"name":"Begin","type":"n8n-nodes-base.webhook"},{"name":"Answer","type":"n8n-nodes-base.respondToWebhook"}],
     "connections":{"Begin":{"main":[[{"node":"Answer"}]]}}}
    """);
var xml = XDocument.Parse(response.BpmnXml);
Check("Response becomes start with incoming sequence flow",
    xml.Descendants(bpmn + "startEvent").Any(e => (string?)e.Attribute("id") == "n8n_Answer") &&
    xml.Descendants(bpmn + "sequenceFlow").Any(e => (string?)e.Attribute("targetRef") == "n8n_Answer"));

var partial = importer.Import("""
    {"nodes":[{"name":"Check","type":"n8n-nodes-base.if","parameters":{"combineOperation":"all","conditions":{
    "string":[{"value1":"={{ $json.left }}","operation":"equals","value2":"yes"},
              {"value1":"={{ $json.right }}","operation":"equals","value2":"yes"}]}}},
    {"name":"Keep","type":"n8n-nodes-base.noOp"}],"connections":{"Check":{"main":[[{"node":"Keep"}]]}}}
    """);
Check("Partial predicate reported as migrated",
    XDocument.Parse(partial.BpmnXml).Descendants(bpmn + "conditionExpression").Single().Value == "left == \"yes\"" &&
    partial.Report.Single(r => r.NodeName == "Check").Disposition == N8nImportDisposition.Migrated);

var collision = importer.Import("""
    {"nodes":[{"name":"A-B","type":"n8n-nodes-base.noOp"},{"name":"A B","type":"n8n-nodes-base.noOp"}]}
    """);
Check("Distinct names share XML ID",
    XDocument.Parse(collision.BpmnXml).Descendants(bpmn + "serviceTask").Count(e => (string?)e.Attribute("id") == "n8n_A_B") == 2);

static void Check(string name, bool observed)
{
    if (!observed)
    {
        throw new InvalidOperationException(name);
    }

    Console.WriteLine($"PASS {name}");
}
