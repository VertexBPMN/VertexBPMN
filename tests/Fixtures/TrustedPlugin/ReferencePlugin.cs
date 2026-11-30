using VertexBPMN.Api.Plugins;

namespace VertexBPMN.TrustedPluginFixture;

public sealed class ReferencePlugin : IPlugin
{
    private bool _initialized;

    public ReferencePlugin() => Record("constructor");

    public Task InitializeAsync(PluginContext context)
    {
        Record("initialized");
        _initialized = true;
        return Task.CompletedTask;
    }

    public Task ShutdownAsync()
    {
        Record("shutdown");
        return Task.CompletedTask;
    }

    public Task EnableAsync() => Task.CompletedTask;
    public Task DisableAsync() => Task.CompletedTask;
    public Task RegisterServicesAsync(PluginServiceContainer serviceContainer) => Task.CompletedTask;
    public Task<List<PluginExtensionPoint>> GetExtensionPointsAsync() => Task.FromResult(new List<PluginExtensionPoint>());

    public Task<object?> ExecuteMethodAsync(string methodName, params object[] parameters)
    {
        if (!_initialized || methodName != "ExecuteAsync")
        {
            throw new InvalidOperationException("Fixture method requires initialization.");
        }
        Record("executed");
        return Task.FromResult<object?>("trusted fixture executed");
    }

    private static void Record(string value)
    {
        var path = Environment.GetEnvironmentVariable("VERTEXBPMN_FIXTURE_TRACE")
            ?? throw new InvalidOperationException("Fixture trace path is missing.");
        File.AppendAllLines(path, [value]);
    }
}
