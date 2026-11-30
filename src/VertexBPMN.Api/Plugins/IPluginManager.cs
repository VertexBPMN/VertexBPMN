namespace VertexBPMN.Api.Plugins;

/// <summary>
/// Plugin Architecture System
/// Olympic-level feature: Innovation Differentiators - Plugin Extensions
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public plugin extension contract retained for implementations in external assemblies.")]
public interface IPluginManager
{
    int LoadedPluginCount { get; }

    Task<PluginLoadResult> LoadPluginAsync(string pluginPath);
    Task<bool> UnloadPluginAsync(string pluginId);
    Task<List<PluginInfo>> GetLoadedPluginsAsync();
    Task<PluginInfo?> GetPluginInfoAsync(string pluginId);
    Task<bool> EnablePluginAsync(string pluginId);
    Task<bool> DisablePluginAsync(string pluginId);
    Task<T?> GetPluginServiceAsync<T>(string pluginId) where T : class;
    Task<PluginExecutionResult> ExecutePluginMethodAsync(string pluginId, string methodName, params object[] parameters);
    Task<PluginExecutionResult> ExecutePluginMethodAsync(string pluginId, string methodName, object[] parameters, CancellationToken cancellationToken)
        => ExecutePluginMethodAsync(pluginId, methodName, parameters);
    Task<List<PluginExtensionPoint>> GetAvailableExtensionPointsAsync();
    Task<bool> RegisterExtensionPointAsync(PluginExtensionPoint extensionPoint);
}
