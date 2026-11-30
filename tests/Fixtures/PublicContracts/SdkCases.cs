using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using VertexBPMN.Sdk;

namespace VertexBPMN.PublicContracts;

internal sealed partial class Probe
{
    private async Task RuntimeAsync()
    {
        Require((await sdk.GetEngineCapabilitiesAsync()).SupportsDurablePersistence, "Expected a persistent engine.");
        var key = Key("runtime");
        Required(await sdk.CreateFormAsync("probe-form", "Approval", """{"components":[{"key":"approved","type":"checkbox","label":"Approved"}]}"""));
        var xml = Process(key, "<userTask id='hold' name='Approve' camunda:formKey='probe-form'/>");
        Require(Required(await sdk.ValidateBpmnAsync(xml)).IsValid, "BPMN validation failed.");
        var definition = Required(await sdk.DeployProcessAsync(xml, key));
        var id = Guid.Parse(definition.Id);
        Require(Required(await sdk.GetProcessDefinitionAsync(id)).Key == key &&
            (await sdk.ListProcessDefinitionsAsync(key)).Any(d => d.Id == definition.Id), "Definition lookup or list differs.");
        var instance = Required(await sdk.StartProcessAsync(key, businessKey: "proof"));
        Require(Required(await sdk.GetProcessInstanceAsync(instance.Id)).BusinessKey == "proof" &&
            (await sdk.ListProcessInstancesAsync(id)).Any(i => i.Id == instance.Id), "Instance lookup or list differs.");
        var task = (await sdk.ListTasksAsync(instance.Id)).Single();
        await sdk.ClaimTaskAsync(task.Id, "probe-user");
        var form = Required(await sdk.GetTaskFormSchemaAsync(task.Id));
        Require(form.Id == task.Id, "Task form schema returned a different task.");
        await ExpectHttpAsync(HttpStatusCode.BadRequest, () => sdk.CompleteTaskAsync(task.Id, new Dictionary<string, object?> { ["unknown"] = true }));
        var values = new Dictionary<string, object?> { ["approved"] = true };
        await ExpectHttpAsync(HttpStatusCode.BadRequest, () => sdk.CompleteTaskAsync(task.Id, values));
        var snapshot = (await RequestAsync(HttpMethod.Get, $"api/task?processInstanceId={instance.Id}")).EnumerateArray().Single();
        var expectedRevision = snapshot.GetProperty("revision").GetInt64();
        var formSchemaHash = snapshot.GetProperty("formSchemaHash").GetString();
        await RequestAsync(HttpMethod.Post, $"api/task/{task.Id}/complete", new { variables = values, expectedRevision, formSchemaHash },
            HttpStatusCode.NoContent, Guid.NewGuid().ToString("N"));
        Require(Required(await sdk.GetProcessInstanceAsync(instance.Id)).State == "Completed", "Completing the task did not resume the process.");
        Require(Required(await sdk.GetRuntimeTraceAsync(instance.Id)).ProcessInstanceId == instance.Id, "Trace does not identify the executed instance.");
        var test = await sdk.StartTestRunAsync(Process(Key("test")), Key("test"));
        Require(test.Instance.State == "Completed", "Test run did not complete.");
        var plainKey = Key("plain");
        Required(await sdk.DeployProcessAsync(Process(plainKey, "<userTask id='hold' name='Approve'/>"), plainKey));
        var plain = Required(await sdk.StartProcessAsync(plainKey));
        var plainTask = (await sdk.ListTasksAsync(plain.Id)).Single();
        await sdk.CompleteTaskAsync(plainTask.Id, values);
        Require(Required(await sdk.GetProcessInstanceAsync(plain.Id)).State == "Completed", "The SDK did not complete an unbound task.");
        Require(await sdk.GetProcessInstanceAsync(Guid.NewGuid()) is null, "Missing instance must return null.");
    }

    private async Task TriggersAsync()
    {
        var key = Key("trigger");
        Required(await sdk.DeployProcessAsync(Process(key), key));
        var trigger = Required(await sdk.CreateWorkflowTriggerAsync("Qualification", key));
        var id = trigger.Trigger.Id;
        await ExpectHttpAsync(HttpStatusCode.Unauthorized, () => sdk.InvokeWorkflowTriggerAsync(id, "incorrect"));
        await sdk.UpdateWorkflowTriggerAsync(id, name: "Updated", enabled: true);
        Require((await sdk.ListWorkflowTriggersAsync()).Single(t => t.Id == id).Name == "Updated", "Updated trigger missing.");
        Require(Required(await sdk.InvokeWorkflowTriggerAsync(id, trigger.Secret, businessKey: "hook")).ProcessDefinitionKey == key, "Trigger did not run the expected process.");
        await sdk.DeleteWorkflowTriggerAsync(id);
        Require(!(await sdk.ListWorkflowTriggersAsync()).Any(t => t.Id == id), "Deleted trigger still listed.");
    }

    private async Task FormsAsync()
    {
        var form = Required(await sdk.CreateFormAsync(Key("form"), "Approval", "{}"));
        var revision = Required(await sdk.GetFormRevisionAsync(form.Id, form.Version));
        Require(revision.Schema == "{}" && (await sdk.ListFormRevisionsAsync(form.Id)).Any(r => r.Id == revision.Id), "Form revision mismatch.");
        Require(await sdk.GetFormRevisionAsync(form.Id, form.Version + 1) is null, "Missing form revision must return null.");
    }

    private async Task ConnectorsAsync()
    {
        var credential = Required(await sdk.CreateCredentialAsync(Key("credential"), "ApiKey", new Dictionary<string,string> { ["key"] = "local-synthetic" }));
        await sdk.RotateCredentialSecretAsync(credential.Id, "key", "rotated-synthetic");
        Require((await sdk.ListCredentialsAsync()).Any(c => c.Id == credential.Id && c.SecretKeys.Contains("key")), "Rotated credential missing.");
        var templates = await sdk.ListConnectorTemplatesAsync();
        Require(templates is not null, "No template list.");
        var connector = Required(await sdk.CreateConnectorAsync(new ConnectorWriteRequest(Key("connector"), "HTTP", "loopback fixture",
            api.BaseAddress!.AbsoluteUri, credential.Id)));
        Require((await sdk.ListConnectorsAsync()).Any(c => c.Id == connector.Id), "Created connector missing.");
        var probe = Required(await sdk.TestConnectorAsync(connector.Id));
        Require(probe.Success && probe.CredentialConfigured, "Connector configuration test failed.");
        Require(await sdk.TestConnectorAsync(Guid.NewGuid().ToString("N")) is null, "Missing connector must return null.");
    }

    private async Task DecisionsAsync()
    {
        var key = Key("decision");
        var xml = $"""
            <definitions xmlns="https://www.omg.org/spec/DMN/20191111/MODEL/" id="d" name="Checks" namespace="urn:check">
              <decision id="{key}" name="{key}"><variable id="v" name="{key}" typeRef="number"/><literalExpression><text>2 + 3</text></literalExpression></decision>
            </definitions>
            """;
        await sdk.DeployDmnAsync(key, "Decision", xml);
        var result = Required(await sdk.EvaluateDecisionAsync(key, new Dictionary<string, object?>()));
        Require(result.Variables.Values.Any(v => v?.ToString() == "5"), "Expected FEEL result 5.");
    }

    private static string Case(string key) => $"""
        <definitions xmlns="https://www.omg.org/spec/CMMN/20151109/MODEL"><case id="{key}" name="Qualification"><casePlanModel id="plan">
         <planItem id="hold" definitionRef="holdDefinition"/><planItem id="event-listener" definitionRef="eventDefinition"/>
         <planningTable><discretionaryItem id="optional-review" definitionRef="optionalDefinition"/></planningTable>
         <humanTask id="holdDefinition"/><userEventListener id="eventDefinition" name="user-event"/>
         <manualTask id="optionalDefinition"/><caseFileItem id="item" name="Item"/>
        </casePlanModel></case></definitions>
        """;

    private async Task CasesAsync()
    {
        var key = Key("case");
        Require(Required(await sdk.DeployCmmnAsync(key, "Case", Case(key))).Key == key, "Wrong case model.");
        var id = Required(await sdk.StartCaseAsync(key)).CaseInstanceId;
        Require(Required(await sdk.TriggerCaseEventAsync(id, "user-event")).CaseInstanceId == id, "Event targeted the wrong case.");
        Require(Required(await sdk.UpdateCaseFileItemAsync(id, "item", "changed")).Trace.Any(t => t.Contains("item", StringComparison.Ordinal)), "Case-file change missing.");
        Require(Required(await sdk.ActivateDiscretionaryItemAsync(id, "optional-review")).Trace.Any(t => t.Contains("optional-review", StringComparison.Ordinal)), "Discretionary activation missing.");
        Require(Required(await sdk.CompleteCasePlanItemAsync(id, "hold")).Trace.Any(t => t.Contains("hold", StringComparison.Ordinal)), "Plan-item completion missing.");
    }

    private async Task ApplicationsAsync()
    {
        var appKey = Key("app");
        var processKey = Key("start");
        var definition = Required(await sdk.DeployProcessAsync(Process(processKey), processKey));
        var content = JsonSerializer.Serialize(new { pages = new[] { new { id = "home", route = "/home" } },
            references = new[] { new { type = "process", key = processKey, id = definition.Id, tenantId = tenant, revision = 1 } } });
        var app = Required(await sdk.CreateApplicationAsync(appKey, "App", content));
        Require(Required(await sdk.GetApplicationAsync(app.Id)).Key == appKey, "Wrong app.");
        string Manifest(int revision) => JsonSerializer.Serialize(new { schemaVersion = "1", artifactKind = "application", key = appKey, revision, hash = "deadbeef" });
        var firstOp = Guid.NewGuid().ToString("N");
        Require(Required(await sdk.PrepareApplicationReleaseAsync(app.Id, firstOp, Manifest(1), 1)).State == "Prepared", "First preparation failed.");
        var first = Required(await sdk.ActivateApplicationReleaseAsync(app.Id, firstOp));
        Require(first.State == "Active", "First activation failed.");
        await sdk.UpdateApplicationAsync(app.Id, appKey, "Updated", 1, content);
        await ExpectHttpAsync(HttpStatusCode.Conflict, () => sdk.UpdateApplicationAsync(app.Id, appKey, "Stale", 1, content));
        Require(Required(await sdk.GetApplicationRevisionAsync(app.Id, 2)).ContentJson.Contains(processKey, StringComparison.Ordinal), "Wrong application revision.");
        var candidate = Required(await sdk.CreateApplicationReleaseCandidateAsync(app.Id, 2));
        Require(Required(await sdk.GetApplicationReleaseCandidateAsync(candidate.Id)).Id == candidate.Id, "Wrong candidate.");
        await sdk.ReleaseApplicationAsync(candidate.Id);
        Require(Required(await sdk.GetApplicationReleasedRevisionAsync(app.Id)).Version == 2, "Wrong released revision.");
        var op = Guid.NewGuid().ToString("N");
        Require(Required(await sdk.PrepareApplicationReleaseAsync(app.Id, op, Manifest(2), 2)).State == "Prepared", "Preparation failed.");
        Require(Required(await sdk.ActivateApplicationReleaseAsync(app.Id, op)).State == "Active", "Activation failed.");
        Require(Required(await sdk.GetApplicationReleaseStatusAsync(app.Id)).OperationId == op, "Wrong active operation.");
        Require(Required(await sdk.GetApplicationReleaseActiveStartAsync(app.Id)).ProcessDefinitionId == definition.Id, "Wrong entry point.");
        var rollback = Required(await sdk.RollbackApplicationReleaseAsync(app.Id, Guid.NewGuid().ToString("N")));
        Require(rollback.State == "Active" && rollback.ApplicationRevisionId == first.ApplicationRevisionId, "Rollback did not reactivate the first revision.");
    }

    private async Task ImportAsync()
    {
        const string source = """{"name":"Public SDK import","nodes":[{"id":"start","name":"Start","type":"n8n-nodes-base.webhook","typeVersion":1,"position":[0,0],"parameters":{}}],"connections":{}}""";
        var implicitTenant = Required(await sdk.ImportN8nWorkflowAsync(source));
        var explicitTenant = Required(await sdk.ImportN8nWorkflowAsync(source, tenant));
        Require(implicitTenant.BpmnXml.Contains("startEvent", StringComparison.Ordinal) && explicitTenant.BpmnXml.Contains("startEvent", StringComparison.Ordinal),
            "n8n import did not create a start event.");
    }

    private static async Task ExpectHttpAsync(HttpStatusCode status, Func<Task> call)
    {
        try { await call(); }
        catch (HttpRequestException error) when (error.StatusCode == status) { return; }
        throw new InvalidDataException($"Expected HTTP {(int)status}.");
    }
}
