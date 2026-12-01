using System.Net.Http.Json;
using Microsoft.Playwright;

using Xunit;

namespace VertexBPMN.Studio.UiTests;

public sealed partial class LocalStudioE2ETestHost
{
	private bool _modelingStudioRunning;
	private string _modelingRole = "Admin";

	internal async Task StartModelingAsync(Uri ollama)
	{
		RunId = Guid.NewGuid().ToString("N");
		_workingDirectory = Directory.CreateTempSubdirectory("VertexBPMN-Modeling-").FullName;
		ApiBaseAddress = new Uri($"http://127.0.0.1:{GetFreePort()}/");
		StudioBaseAddress = new Uri($"http://127.0.0.1:{GetFreePort()}/");
		var env = new Dictionary<string, string?>(StringComparer.Ordinal)
		{
			["ASPNETCORE_ENVIRONMENT"] = "Development",
			["DOTNET_ENVIRONMENT"] = "Development",
			["OperationalMode"] = "Development",
			["PathBase"] = "",
			["Database__ApplyMigrationsOnStartup"] = "true",
			["DependencyRegistry__Provider"] = "Sqlite",
			["ConnectionStrings__DependencyRegistry"] = ModelingConnection("registry"),
			["Runtime__Outbox__Enabled"] = "false",
			["Runtime__Outbox__Provider"] = "Disabled",
			["Modules__Telemetry"] = "false",
			["Modules__Plugins"] = "false",
			["Dependencies__Plugins__Enabled"] = "false",
			["Dependencies__Ai__Enabled"] = "false",
			["Dependencies__Mcp__Enabled"] = "false",
			["Jwt__Audience"] = "vertexbpmn-api",
			["Jwt__Issuer"] = TokenIssuer,
			["Jwt__SecretKey"] = _fixtureSigningKey,
			["Jwt__UseDevelopmentApiKey"] = "false",
			["RateLimiting__PermitLimit"] = "2000",
			["AiModeling__Model"] = "test-invoice",
			["AiModeling__MaxDescriptionLength"] = "200",
			["AiModeling__OllamaEndpoint"] = ollama.AbsoluteUri,
			["AiModeling__GenerationTimeout"] = "00:00:03"
		};
		foreach (var context in new[] { "Bpmn", "Tenants", "Simulation", "ProcessMiningEvents", "Decision" })
		{
			env[$"ConnectionStrings__{context}_Development"] = ModelingConnection(context);
		}
		var (apiProject, configuration) = ModelingProject("VertexBPMN.Api");
		_apiProcess = StartProject(apiProject, configuration, ApiBaseAddress, env, _apiLogs);
		await WaitForEndpointAsync(new Uri(ApiBaseAddress, "api/ready"), _apiProcess, _apiLogs, "Modeling API");
		await SetModelingFlagAsync(true);
		await StartModelingStudioAsync("Admin");
		_playwright = await Playwright.CreateAsync();
		Browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
		{
			Headless = true,
			ExecutablePath = global::Chromium.Path ?? throw new InvalidOperationException("Chromium fehlt.")
		});
	}

	internal async Task StartModelingStudioAsync(string role)
	{
		await StopProcessAsync(_studioProcess);
		_modelingRole = role;
		_modelingStudioRunning = true;
		await WriteStudioAccessTokenAsync();
		var env = BuildStudioEnvironment();
		env["StudioAuthentication__UiTestRole"] = role;
		var (project, configuration) = ModelingProject("VertexBPMN.Studio");
		_studioProcess = StartProject(project, configuration, StudioBaseAddress, env, _studioLogs);
		await WaitForEndpointAsync(new Uri(StudioBaseAddress, "health"), _studioProcess, _studioLogs, "Modeling Studio");
	}

	internal async Task SetModelingFlagAsync(bool enabled)
	{
		using var client = CreateApiClient();
		using var response = await client.PutAsJsonAsync("api/feature-flags/ai-modeling", enabled, TestContext.Current.CancellationToken);
		response.EnsureSuccessStatusCode();
	}

	private string ModelingConnection(string name) => $"Data Source={Path.Combine(_workingDirectory!, name + ".db")};Pooling=False";

	private static (string Project, string Configuration) ModelingProject(string name)
	{
		var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
		return (Path.Combine(root, "src", name, name + ".csproj"), new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name);
	}
}
