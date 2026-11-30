using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using VertexBPMN.Domain.Interfaces;

namespace VertexBPMN.Application;

/// <summary>
/// Service für MCP-Agent-Kommunikation (REST + WebSocket)
/// </summary>
public class McpAgentService : IMcpAgentService, IDisposable
{
	private readonly Dictionary<string, AgentConfig> _agents;
	private readonly McpAgentExchange _exchange;

	public McpAgentService(IConfiguration configuration, HttpClient? httpClient = null)
	{
		var config = configuration.GetSection("McpAgents");
		if (!config.GetChildren().Any())
		{
			config = configuration.GetSection("agents");
		}

		var agentSections = config.GetChildren().ToList();
		if (agentSections.Count == 0)
		{
			throw new InvalidOperationException("No MCP agent configuration found in 'McpAgents' or 'agents'.");
		}

		_agents = agentSections.ToDictionary(
			x => x["name"] ?? throw new InvalidOperationException("MCP agent configuration is missing 'name'."),
			x => new AgentConfig
			{
				Name = x["name"]!,
				Type = x["type"] ?? "REST",
				Url = x["url"] ?? throw new InvalidOperationException("MCP agent configuration is missing 'url'."),
				Auth = x["auth"]
			}, StringComparer.Ordinal);
		_exchange = new McpAgentExchange(httpClient);
	}

	/// <summary>
	/// Ruft einen MCP-Agent synchron/asynchron per REST auf.
	/// </summary>
	public async Task<JsonNode> CallAgentAsync(string agentName, JsonNode input, CancellationToken ct)
	{
		if (!_agents.TryGetValue(agentName, out var agent))
		{
			throw new ArgumentException($"Agent '{agentName}' nicht gefunden.");
		}

		return await _exchange.CallAsync(new Uri(agent.Url, UriKind.Absolute), input, ct);
	}

	/// <summary>
	/// Wartet auf eine Antwort eines MCP-Agents (z.B. WebSocket, CorrelationId)
	/// </summary>
	public Task<JsonNode> WaitForAgentResponseAsync(string correlationId, CancellationToken ct) => _exchange.WaitAsync(correlationId, ct);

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

	private sealed class AgentConfig
	{
		public string Name { get; set; } = "";
		public string Type { get; set; } = "REST";
		public string Url { get; set; } = "";
		public string? Auth { get; set; }
	}
}
