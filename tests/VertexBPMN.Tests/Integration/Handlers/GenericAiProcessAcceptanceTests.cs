using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VertexBPMN.Application.Configuration;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Integration.Handlers;

public sealed class GenericAiProcessAcceptanceTests
{
    [Fact]
    public async Task RegisteredGenericProviderWritesActualResponseIntoCompletedBpmnInstance()
    {
        var ct = TestContext.Current.CancellationToken;
        var answer = Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var provider = builder.Build();
        provider.MapPost("/chat", async (HttpContext http) =>
        {
            var body = await http.Request.ReadFromJsonAsync<JsonElement>(http.RequestAborted);
            Assert.Equal("process-test", body.GetProperty("model").GetString());
            Assert.Contains("classify this order", body.GetProperty("messages").GetRawText(), StringComparison.Ordinal);
            return Results.Json(new { choices = new[] { new { message = new { content = answer } } } });
        });
        await provider.StartAsync(ct);
        var dependencies = new DependencyOptions();
        dependencies.Ai.Models["local"] = new AiModelOptions { Provider = "local", Model = "process-test", Endpoint = provider.Urls.Single() + "/chat" };
        await using var api = new CustomWebApplicationFactory().WithTestServices(services => services.AddSingleton(dependencies));
        using var client = api.CreateClient();
        const string bpmn = """
            <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:z="http://zeebe.io/schema/zeebe/1.0" targetNamespace="urn:ai">
              <process id="classify" isExecutable="true"><startEvent id="s"/><sequenceFlow id="a" sourceRef="s" targetRef="ai"/>
                <serviceTask id="ai"><extensionElements><z:taskDefinition type="ai:generic"/><z:taskHeaders>
                  <z:header key="ai:provider" value="local"/><z:header key="ai:model" value="process-test"/>
                  <z:header key="ai:prompt" value="classify this order"/><z:header key="ai:resultVariable" value="classification"/>
                </z:taskHeaders></extensionElements></serviceTask><sequenceFlow id="b" sourceRef="ai" targetRef="e"/><endEvent id="e"/>
              </process></definitions>
            """;
        using var deployed = await client.PostAsJsonAsync("/api/repository", new { bpmnXml = bpmn, name = "classify", tenantId = "tenant-a" }, ct);
        deployed.EnsureSuccessStatusCode();
        using var started = await client.PostAsJsonAsync("/api/runtime/start", new { processDefinitionKey = "classify", tenantId = "tenant-a" }, ct);
        started.EnsureSuccessStatusCode();
        var id = (await started.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();
        await using var scope = api.Services.CreateAsyncScope();
        var saved = await scope.ServiceProvider.GetRequiredService<BpmnDbContext>().ProcessInstances.AsNoTracking().SingleAsync(i => i.Id == id, ct);
        Assert.Equal("Completed", saved.State);
        Assert.Equal(answer, JsonSerializer.SerializeToElement(saved.Variables["classification"]).GetString());
    }
}
