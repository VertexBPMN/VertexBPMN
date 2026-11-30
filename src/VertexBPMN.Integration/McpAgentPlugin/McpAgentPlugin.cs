using System.Text.Json;
using System.Text.Json.Nodes;
using VertexBPMN.Api.Plugins;
using VertexBPMN.Application;

namespace VertexBPMN.McpAgentPlugin;
/// <summary>
/// BPMN-Plugin für MCP-Agent-Integration (Service Task mit implementation="mcp-agent")
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "MA0049", Justification = "Published plugin type and namespace are retained for external plugin discovery and callers.")]
public class McpAgentPlugin : IPlugin, IDisposable
{
	private Dictionary<string, AgentConfig> _agents = new(StringComparer.Ordinal);
	private readonly McpAgentExchange _exchange;
	private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
	private bool _enabled = true;

	public McpAgentPlugin() : this(null) { }

	public McpAgentPlugin(HttpClient? httpClient) => _exchange = new McpAgentExchange(httpClient);


	// IPlugin: Initialisierung
	public async Task InitializeAsync(PluginContext context)
	{
		// Konfiguration laden
		if (context.Configuration["agentsConfigPath"] is string configPath && File.Exists(configPath))
		{
			var configJson = await File.ReadAllTextAsync(configPath);
			var config = JsonNode.Parse(configJson)?["agents"]?.AsArray()
				?? throw new InvalidDataException($"Agent configuration '{configPath}' must contain an 'agents' array.");
			_agents = new(StringComparer.Ordinal);
			foreach (var x in config)
			{
				var agent = x ?? throw new InvalidDataException($"Agent configuration '{configPath}' contains a null entry.");
				var name = agent["name"]?.GetValue<string>()
					?? throw new InvalidDataException($"Agent configuration '{configPath}' contains an agent without a name.");
				_agents[name] = new AgentConfig
				{
					Name = name,
					Type = agent["type"]?.GetValue<string>()
						?? throw new InvalidDataException($"Agent '{name}' has no type."),
					Url = agent["url"]?.GetValue<string>()
						?? throw new InvalidDataException($"Agent '{name}' has no URL."),
					Auth = agent["auth"]?.GetValue<string>()
				};
			}
		}
		// Extension Point Registrierung (Service Task Handler)
		// ...optional: weitere Initialisierung...
		await Task.CompletedTask;
	}

	public Task ShutdownAsync() => DisableAsync();

	public async Task EnableAsync()
	{
		_enabled = true;
		await Task.CompletedTask;
	}

	public async Task DisableAsync()
	{
		_enabled = false;
		await Task.CompletedTask;
	}

	public async Task RegisterServicesAsync(PluginServiceContainer serviceContainer)
	{
		// Beispiel: Service für andere Plugins bereitstellen
		serviceContainer.RegisterService<McpAgentPlugin>(this);
		await Task.CompletedTask;
	}

	public Task<object?> ExecuteMethodAsync(string methodName, params object[] parameters)
		=> ExecuteMethodAsync(methodName, parameters, CancellationToken.None);

	public async Task<object?> ExecuteMethodAsync(string methodName, object[] parameters, CancellationToken cancellationToken)
	{
		if (methodName == "ExecuteAsync" && parameters is [JsonElement { ValueKind: JsonValueKind.Object } parameter])
		{
			var activity = parameter.Deserialize<ActivityExecutionContext>(WebJson) ?? throw new JsonException("Missing activity context.");
			var result = await ExecuteAsync(activity, cancellationToken);
			return result.Success ? result.OutputVariables : throw new InvalidOperationException(result.Error);
		}
		return methodName switch
		{
			"CallAgentAsync" => parameters.Length == 2 && parameters[0] is AgentConfig agent && parameters[1] is JsonNode input
				? await CallAgentAsync(agent, input, cancellationToken) : null,
			_ => throw new ArgumentException("Unsupported agent operation or parameters.", nameof(methodName))
		};
	}

	public async Task<List<PluginExtensionPoint>> GetExtensionPointsAsync()
	{
		// Extension Point für Service Task Handler
		var ext = new PluginExtensionPoint
		{
			Id = "mcp-agent-service-task",
			Name = "MCP-Agent Service Task Handler",
			Description = "Service Task Handler für MCP-Agent Integration",
			InterfaceType = typeof(ICustomActivityBehavior).FullName!,
			Parameters = new Dictionary<string, PluginParameter>(StringComparer.Ordinal)
			{
				{ "agentName", new PluginParameter { Name = "agentName", Type = "string", Required = true } }
			}
		};
		return await Task.FromResult(new List<PluginExtensionPoint> { ext });
	}

	// Optional: Handler für Service Tasks (kann über Extension Point angebunden werden)
	public Task<ActivityExecutionResult> ExecuteAsync(ActivityExecutionContext context) => ExecuteAsync(context, CancellationToken.None);

	public async Task<ActivityExecutionResult> ExecuteAsync(ActivityExecutionContext context, CancellationToken cancellationToken)
	{
		if (!_enabled)
		{
			return new ActivityExecutionResult { Success = false, Error = "Plugin disabled" };
		}
		var agentName = context.Configuration.TryGetValue("agentName", out var nameObj) ? nameObj?.ToString() : null;
		if (agentName == null || !_agents.TryGetValue(agentName, out var agent))
		{
			return new ActivityExecutionResult { Success = false, Error = $"MCP-Agent '{agentName}' nicht gefunden." };
		}
		var input = JsonNode.Parse(JsonSerializer.Serialize(context.Variables))!;
		try
		{
			var response = await _exchange.ExecuteAsync(new Uri(agent.Url, UriKind.Absolute), input, cancellationToken);
			var outputVars = new Dictionary<string, object?>(StringComparer.Ordinal);
			foreach (var kv in response.AsObject())
			{
				outputVars[kv.Key] = kv.Value is JsonValue v ? v.GetValue<object>() : kv.Value?.ToJsonString();
			}
#pragma warning disable CS8619 // The legacy plugin contract has non-nullable values, but JSON null remains a valid output; preserve it without replacing it with a fabricated value.
			return new ActivityExecutionResult { Success = true, OutputVariables = outputVars };
#pragma warning restore CS8619
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			return new ActivityExecutionResult { Success = false, Error = ex.Message };
		}
	}

	public Task<JsonNode> CallAgentAsync(AgentConfig agent, JsonNode input, CancellationToken ct) =>
		_exchange.CallAsync(new Uri(agent.Url, UriKind.Absolute), input, ct);

	public Task<JsonNode> WaitForAgentResponseAsync(string correlationId, CancellationToken ct) => _exchange.WaitAsync(correlationId, ct);

	public class AgentConfig
	{
		public string Name { get; set; } = "";
		public string Type { get; set; } = "REST";
		public string Url { get; set; } = "";
		public string? Auth { get; set; }
	}

	public void Dispose()
	{
		Dispose(disposing: true);
		GC.SuppressFinalize(this);
	}

	protected virtual void Dispose(bool disposing)
	{
		if (disposing)
		{
			_exchange.Dispose();
		}
	}
}
