using Microsoft.Playwright;

namespace VertexBPMN.Studio.UiTests;

public sealed partial class LocalStudioE2ETestHost
{
	internal async Task StartRegistryStudioAsync(string role, Uri studioApi)
	{
		await StopProcessAsync(_studioProcess);
		_modelingRole = role;
		await WriteStudioAccessTokenAsync();
		var environment = BuildStudioEnvironment();
		environment["ApiBaseUrl"] = studioApi.AbsoluteUri;
		environment["StudioAuthentication__UiTestRole"] = role;
		var (project, configuration) = ModelingProject("VertexBPMN.Studio");
		_studioProcess = StartProject(project, configuration, StudioBaseAddress, environment, _studioLogs);
		await WaitForEndpointAsync(new Uri(StudioBaseAddress, "health"), _studioProcess, _studioLogs, "Registry Studio");
	}

	internal async Task<IPage> CreateRegistryPageAsync()
	{
		await WriteStudioAccessTokenAsync();
		// Registry scenarios type synthetic secrets. Keep screenshots and Playwright traces disabled.
		return await Browser.NewPageAsync();
	}
}
