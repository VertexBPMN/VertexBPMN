using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

[Trait("Category", "StudioCapacity")]
public sealed class LocalStudioCapacityTests(LocalStudioE2ETestHost host) : IClassFixture<LocalStudioE2ETestHost>
{
    private static readonly string[] Users = ["vertexbpmn-user", "vertexbpmn-role-revocation", "vertexbpmn-admin"];
    private readonly ConcurrentQueue<string> _timings = new();

    [Fact]
    public async Task AuthenticatedSessionsSwitchEditorsAndStepWhileTheRuntimeAcceptsStarts()
    {
        Assert.SkipUnless(LocalStudioE2ETestHost.CapacityEnabled, "Run with scripts/test-studio-capacity.ps1.");
        var ct = TestContext.Current.CancellationToken;
        var folder = LocalStudioE2ETestHost.CapacityResults;
        await using var phases = new StreamWriter(Path.Combine(folder, "phases.csv")) { AutoFlush = true };
        await phases.WriteLineAsync("utc,phase");
        using var samples = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var database = host.RecordCapacityDatabaseAsync(samples.Token);
        try
        {
            using var api = host.CreateApiClient();
            var debugKey = "debug_" + host.RunId;
            var processKey = "load_" + host.RunId;
            await DeployAsync(api, processKey, false, ct);
            await DeployAsync(api, debugKey, true, ct);
            await WaitForMeasurementWindowAsync(folder, ct);
            await MarkAsync(phases, "warmup");
            await StartAsync(api, processKey, ct);
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            await MarkAsync(phases, "open");
            var logins = await Task.WhenAll(Users.Select(user => OpenSessionAsync(user, ct)));
            try
            {
                await MarkAsync(phases, "load");
                await Task.WhenAll(RunStartsAsync(api, processKey, ct),
                    Task.WhenAll(logins.Select(page => ExerciseSessionAsync(page, api, debugKey, ct))));
            }
            finally
            {
                await MarkAsync(phases, "closing");
                await Task.WhenAll(logins.Select(page => page.Context.CloseAsync()));
            }
            await MarkAsync(phases, "cooldown");
            await Task.Delay(TimeSpan.FromSeconds(195), ct);
            await MarkAsync(phases, "complete");
        }
        finally
        {
            await samples.CancelAsync();
            try
            {
                await database;
            }
            catch (OperationCanceledException) when (samples.IsCancellationRequested)
            {
                // Sampling ends after the cooldown.
            }
            await File.WriteAllLinesAsync(Path.Combine(folder, "latency.csv"), _timings.Prepend("operation,milliseconds"), CancellationToken.None);
        }
    }

    private static Task MarkAsync(StreamWriter writer, string phase)
        => writer.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"{DateTime.UtcNow:O},{phase}"));

    private static async Task WaitForMeasurementWindowAsync(string folder, CancellationToken cancellationToken)
    {
        var gate = Path.Combine(folder, "hold-before-warmup");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));
        while (File.Exists(gate))
        {
            await Task.Delay(TimeSpan.FromSeconds(1), deadline.Token);
        }
    }

    private async Task<IPage> OpenSessionAsync(string user, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = await host.Browser.NewContextAsync();
        try
        {
            var page = await context.NewPageAsync();
            var started = Stopwatch.GetTimestamp();
            await page.GotoAsync(host.StudioBaseAddress.ToString());
            await page.Locator("#username").FillAsync(user);
            await page.Locator("#password").FillAsync(Environment.GetEnvironmentVariable("VERTEXBPMN_KEYCLOAK_TEST_USER_PASSWORD")
                ?? throw new InvalidOperationException("The local OIDC test password is required."));
            await page.Locator("#kc-login").ClickAsync();
            await page.GetByRole(AriaRole.Heading, new() { Name = "Dashboard", Exact = true }).WaitForAsync();
            await page.Locator("[data-interactive-ready='true']").WaitForAsync();
            Record("login", started);
            return page;
        }
        catch
        {
            await context.CloseAsync();
            throw;
        }
    }

    private async Task ExerciseSessionAsync(IPage page, HttpClient api, string debugKey, CancellationToken ct)
    {
        foreach (var heading in new[] { "BPMN Modeler", "DMN Modeler" })
        {
            var started = Stopwatch.GetTimestamp();
            await page.GetByRole(AriaRole.Navigation).GetByRole(AriaRole.Link, new() { Name = heading, Exact = true }).ClickAsync();
            await page.GetByRole(AriaRole.Heading, new() { Name = heading, Exact = true }).First.WaitForAsync();
            await page.Locator("[data-modeler-ready='true']").First.WaitForAsync();
            Record("editor", started);
        }
        var instance = await StartAsync(api, debugKey, ct);
        await page.GetByRole(AriaRole.Navigation).GetByRole(AriaRole.Link, new() { Name = "Debugging", Exact = true }).ClickAsync();
        var instanceInput = page.GetByLabel("Process instance id", new() { Exact = true });
        await instanceInput.FillAsync(instance.ToString());
        await instanceInput.PressAsync("Tab");
        await page.GetByRole(AriaRole.Button, new() { Name = "Start session", Exact = true }).ClickAsync();
        await Assertions.Expect(page.GetByLabel("Session id", new() { Exact = true })).Not.ToHaveValueAsync("");
        var step = Stopwatch.GetTimestamp();
        await page.GetByRole(AriaRole.Button, new() { Name = "Step over", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator("body")).ToContainTextAsync("\"endActivity\"");
        var state = await api.GetFromJsonAsync<JsonElement>($"api/visual-debugger/instance/{instance}/state", ct);
        Assert.Equal("next", state.GetProperty("currentActivityId").GetString());
        Record("debug_step", step);
        await page.GetByRole(AriaRole.Button, new() { Name = "Continue", Exact = true }).ClickAsync();
        await Assertions.Expect(page.Locator("body")).ToContainTextAsync("\"processCompleted\"");
        // Complete the normal message wait through the runtime after measuring the debugger.
        using var release = await api.PostAsJsonAsync("api/vertex/message",
            new { messageName = "release", processInstanceId = instance, tenantId = host.TenantId }, ct);
        release.EnsureSuccessStatusCode();
        Assert.Equal("correlated", (await release.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("resultType").GetString());
    }

    private async Task RunStartsAsync(HttpClient api, string processKey, CancellationToken ct)
    {
        using var clock = new PeriodicTimer(TimeSpan.FromSeconds(1));
        for (var i = 0; i < 45; i++)
        {
            await clock.WaitForNextTickAsync(ct);
            var started = Stopwatch.GetTimestamp();
            await StartAsync(api, processKey, ct);
            Record("process_start", started);
        }
    }

    private void Record(string operation, long started)
        => _timings.Enqueue(string.Create(CultureInfo.InvariantCulture, $"{operation},{Stopwatch.GetElapsedTime(started).TotalMilliseconds:F3}"));

    private async Task<Guid> StartAsync(HttpClient api, string key, CancellationToken ct)
    {
        using var response = await api.PostAsJsonAsync("api/runtime/start",
            new { processDefinitionKey = key, businessKey = Guid.NewGuid().ToString("N"), tenantId = host.TenantId }, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();
    }

    private async Task DeployAsync(HttpClient api, string key, bool debug, CancellationToken ct)
    {
        var flow = debug
            ? """<intermediateCatchEvent id="wait"><messageEventDefinition messageRef="msg"/></intermediateCatchEvent><sequenceFlow id="f1" sourceRef="start" targetRef="wait"/><sequenceFlow id="f2" sourceRef="wait" targetRef="next"/><task id="next"/><sequenceFlow id="f3" sourceRef="next" targetRef="end"/>"""
            : """<sequenceFlow id="f1" sourceRef="start" targetRef="end"/>""";
        var xml = $"""<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:capacity"><message id="msg" name="release"/><process id="{key}" isExecutable="true"><startEvent id="start"/>{flow}<endEvent id="end"/></process></definitions>""";
        using var response = await api.PostAsJsonAsync("api/repository", new { bpmnXml = xml, name = key, tenantId = host.TenantId }, ct);
        response.EnsureSuccessStatusCode();
        host.RegisterProcessDefinitionCleanup(key, host.TenantId);
    }
}
