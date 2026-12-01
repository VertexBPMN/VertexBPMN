using System.Text.Json;
using System.Text;
using System.Xml;
using Microsoft.Extensions.Options;
using System.Xml.Linq;
using VertexBPMN.Domain.Interfaces;

namespace VertexBPMN.Application.Import;

public sealed partial class N8nWorkflowImporter : IN8nWorkflowImporter
{
	private static readonly XNamespace Bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
	private static readonly XNamespace BpmnDi = "http://www.omg.org/spec/BPMN/20100524/DI";
	private static readonly XNamespace Dc = "http://www.omg.org/spec/DD/20100524/DC";
	private static readonly XNamespace Di = "http://www.omg.org/spec/DD/20100524/DI";
	private static readonly XNamespace Vertex = "https://vertexbpmn.dev/schema/1.0";

	private static readonly JsonElement EmptyParameters = JsonSerializer.SerializeToElement(new Dictionary<string, object>(StringComparer.Ordinal));
	private readonly N8nImportLimits _limits;

	public N8nWorkflowImporter() : this(Options.Create(new N8nImportLimits())) { }

	public N8nWorkflowImporter(IOptions<N8nImportLimits> limits) => _limits = limits.Value;

	public N8nImportResult Import(string workflowJson) => Import(workflowJson, []);

	public N8nImportResult Import(string workflowJson, IReadOnlyList<CredentialMetadata> credentials)
	{
		using var document = ReadWorkflow(workflowJson);
		var graph = ParseWorkflow(document.RootElement);
		return ConvertWorkflow(graph, credentials, new HashSet<string>(StringComparer.Ordinal));
	}

	public async ValueTask<N8nImportResult> ImportAsync(string workflowJson, IReadOnlyList<CredentialMetadata> credentials,
		string tenantId, IRepositoryService repository, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
		cancellationToken.ThrowIfCancellationRequested();
		using var document = ReadWorkflow(workflowJson);
		var graph = ParseWorkflow(document.RootElement);
		var keys = new HashSet<string>(StringComparer.Ordinal);
		foreach (var key in graph.Nodes.Select(TargetKey).OfType<string>().Distinct(StringComparer.Ordinal))
		{
			var definition = await repository.GetLatestByKeyAsync(key, tenantId, cancellationToken);
			if (definition?.Key == key && definition.TenantId == tenantId) { keys.Add(key); }
		}
		cancellationToken.ThrowIfCancellationRequested();
		return ConvertWorkflow(graph, credentials, keys);
	}

	private JsonDocument ReadWorkflow(string workflowJson)
	{
		ArgumentNullException.ThrowIfNull(workflowJson);
		if (workflowJson.Length > _limits.MaxBytes || Encoding.UTF8.GetByteCount(workflowJson) > _limits.MaxBytes)
		{
			throw new ArgumentException("The n8n workflow exceeds the configured byte limit.");
		}
		return ReadDocument(workflowJson) ?? throw new JsonException("Invalid n8n JSON or configured depth exceeded.");
	}

	private Workflow ParseWorkflow(JsonElement root)
	{
		if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("nodes", out var nodeArray) ||
			nodeArray.ValueKind != JsonValueKind.Array || nodeArray.GetArrayLength() == 0)
		{
			throw new ArgumentException("An n8n workflow must contain a non-empty nodes array.");
		}
		if (nodeArray.GetArrayLength() > _limits.MaxNodes)
		{
			throw new ArgumentException("The n8n workflow exceeds the configured node limit.");
		}
		var workflowName = root.TryGetProperty("name", out _) ? SafeLabel(root, "name", "workflow") : null;
		var nodes = nodeArray.EnumerateArray().Select(ParseNode).ToArray();
		var processId = $"n8n_{Sanitize(workflowName ?? "workflow")}";
		var ids = AllocateNodeIds(nodes, processId);
		var reports = new List<N8nImportReportItem>();
		var outgoing = ParseConnections(root, ids, reports);
		if (root.TryGetProperty("settings", out var workflowSettings) && !N8nConditionTranslator.HasOnly(workflowSettings))
		{
			reports.Add(new(workflowName ?? "workflow", "workflow", N8nImportDisposition.NeedsReview,
				"Workflow settings require manual review.") { Code = "N8N_WORKFLOW_SETTINGS" });
		}
		return new(processId, workflowName, nodes, outgoing, ids, reports);
	}

	private static N8nImportResult ConvertWorkflow(Workflow workflow, IReadOnlyList<CredentialMetadata> credentials, IReadOnlySet<string> calledKeys)
	{
		var (processId, workflowName, nodes, outgoing, ids, reports) = workflow;
		var process = BuildProcess(processId, workflowName, nodes, outgoing, ids, reports, credentials, calledKeys);
		var definitions = new XDocument(new XElement(
			Bpmn + "definitions",
			new XAttribute(XNamespace.Xmlns + "bpmndi", BpmnDi),
			new XAttribute(XNamespace.Xmlns + "dc", Dc),
			new XAttribute(XNamespace.Xmlns + "di", Di),
			new XAttribute(XNamespace.Xmlns + "vertex", Vertex),
			new XAttribute("targetNamespace", "https://vertexbpmn.dev/import/n8n"),
			process.Descendants(Bpmn + "messageEventDefinition").Select(e => (string)e.Attribute("messageRef")!).Distinct(StringComparer.Ordinal)
				.Select(m => new XElement(Bpmn + "message", new XAttribute("id", m), new XAttribute("name", processId + "_" + m))),
			process,
			CreateDiagram(process, processId)));
		return new N8nImportResult(definitions.ToString(SaveOptions.DisableFormatting), reports);
	}

	private JsonDocument? ReadDocument(string workflow)
	{
		try
		{
			return JsonDocument.Parse(workflow, new JsonDocumentOptions { MaxDepth = _limits.MaxDepth, AllowDuplicateProperties = false });
		}
		catch (JsonException)
		{
			// Parser diagnostics can contain user-controlled property names.
			return null;
		}
	}

	private static XElement BuildProcess(string processId, string? workflowName, N8nNode[] nodes, List<N8nFlow> outgoing, Dictionary<string, string> ids,
		List<N8nImportReportItem> reports, IReadOnlyList<CredentialMetadata> credentials, IReadOnlySet<string> calledKeys)
	{
		var process = new XElement(Bpmn + "process", new XAttribute("id", processId), new XAttribute("name", workflowName ?? "Imported n8n workflow"), new XAttribute("isExecutable", "true"));
		var incoming = outgoing.Select(f => f.Target).ToHashSet(StringComparer.Ordinal);
		var bySource = outgoing.ToLookup(f => f.Source, StringComparer.Ordinal);
		var elements = new Dictionary<string, XElement>(StringComparer.Ordinal);
		foreach (var node in nodes)
		{
			var element = CreateElement(node, ids[node.Name], incoming.Contains(node.Name), reports, credentials, calledKeys);
			foreach (var flow in bySource[node.Name])
			{
				element.Add(new XElement(Bpmn + "outgoing", flow.Id));
			}
			process.Add(element);
			elements.Add(node.Name, element);
		}

		var flows = new Dictionary<string, XElement>(StringComparer.Ordinal);
		foreach (var flow in outgoing)
		{
			var sequence = new XElement(Bpmn + "sequenceFlow", new XAttribute("id", flow.Id),
				new XAttribute("sourceRef", ids[flow.Source]), new XAttribute("targetRef", ids[flow.Target]));
			process.Add(sequence);
			flows.Add(flow.Id, sequence);
		}
		foreach (var node in nodes)
		{
			var element = elements[node.Name];
			if (element.Name == Bpmn + "exclusiveGateway")
			{
				ConfigureDecision(process, node, element, bySource[node.Name].OrderBy(f => f.Branch).ToArray(), flows, reports);
			}
			else if (!bySource.Contains(node.Name))
			{
				var stem = ids[node.Name][4..];
				var endId = $"end_{stem}";
				var flowId = $"end_flow_{stem}";
				element.Add(new XElement(Bpmn + "outgoing", flowId));
				process.Add(new XElement(Bpmn + "endEvent", new XAttribute("id", endId), new XAttribute("name", $"End {node.Name}"), new XElement(Bpmn + "incoming", flowId)));
				process.Add(new XElement(Bpmn + "sequenceFlow", new XAttribute("id", flowId), new XAttribute("sourceRef", ids[node.Name]), new XAttribute("targetRef", endId)));
			}
		}
		return process;
	}

	private static XElement CreateDiagram(XElement process, string processId)
	{
		var flowNodes = process.Elements()
			.Where(element => element.Name.Namespace == Bpmn && element.Name.LocalName != "sequenceFlow")
			.ToArray();
		var bounds = new Dictionary<string, (double X, double Y, double Width, double Height)>(StringComparer.Ordinal);
		var plane = new XElement(
			BpmnDi + "BPMNPlane",
			new XAttribute("id", $"{processId}_plane"),
			new XAttribute("bpmnElement", processId));

		for (var index = 0; index < flowNodes.Length; index++)
		{
			var node = flowNodes[index];
			var id = RequiredElementId(node);
			var isEvent = node.Name.LocalName.EndsWith("Event", StringComparison.Ordinal);
			var isGateway = node.Name.LocalName.EndsWith("Gateway", StringComparison.Ordinal);
			var width = (isEvent, isGateway) switch { (true, _) => 36d, (_, true) => 50d, _ => 100d };
			var height = (isEvent, isGateway) switch { (true, _) => 36d, (_, true) => 50d, _ => 80d };
			var x = 120d + (index * 180d);
			var y = 120d + (index % 2 * 100d);
			bounds[id] = (x, y, width, height);
			plane.Add(new XElement(
				BpmnDi + "BPMNShape",
				new XAttribute("id", $"{id}_di"),
				new XAttribute("bpmnElement", id),
				new XElement(
					Dc + "Bounds",
					new XAttribute("x", x),
					new XAttribute("y", y),
					new XAttribute("width", width),
					new XAttribute("height", height))));
		}

		AddEdges(plane, process, bounds);

		return new XElement(
			BpmnDi + "BPMNDiagram",
			new XAttribute("id", $"{processId}_diagram"),
			plane);
	}

	private static void AddEdges(XElement plane, XElement process, Dictionary<string, (double X, double Y, double Width, double Height)> bounds)
	{
		foreach (var flow in process.Elements(Bpmn + "sequenceFlow"))
		{
			var id = RequiredElementId(flow);
			var sourceId = (string?)flow.Attribute("sourceRef");
			var targetId = (string?)flow.Attribute("targetRef");
			if (sourceId is null || targetId is null
								 || !bounds.TryGetValue(sourceId, out var source)
								 || !bounds.TryGetValue(targetId, out var target))
			{
				continue;
			}

			plane.Add(new XElement(
				BpmnDi + "BPMNEdge",
				new XAttribute("id", $"{id}_di"),
				new XAttribute("bpmnElement", id),
				new XElement(Di + "waypoint", new XAttribute("x", source.X + source.Width), new XAttribute("y", source.Y + (source.Height / 2))),
				new XElement(Di + "waypoint", new XAttribute("x", target.X), new XAttribute("y", target.Y + (target.Height / 2)))));
		}
	}

	private static string RequiredElementId(XElement element) =>
		(string?)element.Attribute("id")
		?? throw new InvalidOperationException($"Imported BPMN element '{element.Name.LocalName}' has no id.");

	private static Dictionary<string, string> AllocateNodeIds(N8nNode[] nodes, string processId)
	{
		var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { processId, $"{processId}_plane", $"{processId}_diagram" };
		var ids = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var name in nodes.Select(n => n.Name))
		{
			var stem = Sanitize(name);
			var key = stem;
			var suffix = 2;
			while (!ReserveIds(key, used))
			{
				key = $"{stem}_{suffix++}";
			}
			if (!ids.TryAdd(name, $"n8n_{key}"))
			{
				throw new ArgumentException("Duplicate n8n node names cannot be connected unambiguously.");
			}
		}
		return ids;
	}

	private static bool ReserveIds(string key, HashSet<string> used)
	{
		string[] candidates = [$"n8n_{key}", $"n8n_{key}_di", $"end_{key}", $"end_{key}_di", $"end_flow_{key}", $"end_flow_{key}_di"];
		if (candidates.Any(used.Contains)) { return false; }
		used.UnionWith(candidates);
		return true;
	}

	private string SafeLabel(JsonElement element, string property, string fallback)
	{
		if (!element.TryGetProperty(property, out var value)) { return fallback; }
		if (value.ValueKind != JsonValueKind.String) { throw new ArgumentException("Invalid n8n name or type."); }
		var label = value.GetString()!;
		if (label.Length > _limits.MaxLabelLength) { throw new ArgumentException("The n8n label exceeds the configured length."); }
		return XmlConvert.VerifyXmlChars(label);
	}

	private N8nNode ParseNode(JsonElement node)
	{
		if (node.ValueKind != JsonValueKind.Object) { throw new ArgumentException("Invalid n8n node."); }
		var type = SafeLabel(node, "type", "unknown");
		var parameters = node.TryGetProperty("parameters", out var settings) ? settings : EmptyParameters;
		decimal? version = null;
		if (node.TryGetProperty("typeVersion", out var rawVersion))
		{
			version = rawVersion.ValueKind == JsonValueKind.Number && rawVersion.TryGetDecimal(out var number) ? number : -1;
		}
		return new N8nNode(SafeLabel(node, "name", "unnamed"), type,
			node.TryGetProperty("credentials", out var credentials) ? credentials : default, parameters, version,
			type == "n8n-nodes-base.if" ? N8nConditionTranslator.ForIf(parameters, version) : null,
			node.EnumerateObject().Any(p => p.Name switch
			{
				"name" or "type" or "typeVersion" or "parameters" or "credentials" or "id" or "position" or
				"notes" or "notesInFlow" or "webhookId" or "color" => false,
				"disabled" or "retryOnFail" or "alwaysOutputData" or "executeOnce" or "continueOnFail" => p.Value.ValueKind != JsonValueKind.False,
				_ => true
			}));
	}

	private List<N8nFlow> ParseConnections(JsonElement root, Dictionary<string, string> ids, List<N8nImportReportItem> reports)
	{
		if (!root.TryGetProperty("connections", out var connections))
		{
			return [];
		}

		if (connections.ValueKind != JsonValueKind.Object) { throw new ArgumentException("Invalid n8n connections."); }
		var flows = new List<N8nFlow>();
		var index = 0;
		var connectionCount = 0;
		foreach (var source in connections.EnumerateObject())
		{
			if (source.Value.ValueKind != JsonValueKind.Object || !ids.ContainsKey(source.Name))
			{
				throw new ArgumentException("Invalid n8n connection source.");
			}
			foreach (var port in source.Value.EnumerateObject().Where(p => p.Name != "main"))
			{
				ReportNonMainConnections(source.Name, port, ids, reports, ref connectionCount);
			}
			if (!source.Value.TryGetProperty("main", out var main)) { continue; }
			if (main.ValueKind != JsonValueKind.Array) { throw new ArgumentException("Invalid n8n main connections."); }

			var branchIndex = -1;
			foreach (var branch in main.EnumerateArray())
			{
				branchIndex++;
				if (branch.ValueKind != JsonValueKind.Array)
				{
					throw new ArgumentException("Invalid n8n connection branch.");
				}

				foreach (var target in branch.EnumerateArray())
				{
					CheckConnectionCount(++connectionCount);
					if (N8nConditionTranslator.Text(target, "node") is not { } value || !ids.ContainsKey(value))
					{
						throw new ArgumentException("Invalid n8n connection target.");
					}
					if ((target.TryGetProperty("type", out _) && N8nConditionTranslator.Text(target, "type") != "main") ||
						(target.TryGetProperty("index", out var input) && (input.ValueKind != JsonValueKind.Number || !input.TryGetInt32(out var slot) || slot != 0)))
					{
						reports.Add(new(value, "connection", N8nImportDisposition.NeedsReview,
							"The target input port requires manual mapping.") { Code = "N8N_CONNECTION_INPUT" });
					}
					flows.Add(new N8nFlow(source.Name, value, $"flow_{++index}", branchIndex));
				}
			}
		}
		return flows;
	}

	private void CheckConnectionCount(int count)
	{
		if (count > _limits.MaxConnections) { throw new ArgumentException("The n8n workflow exceeds the configured connection limit."); }
	}

	private void ReportNonMainConnections(string source, JsonProperty port, Dictionary<string, string> ids, List<N8nImportReportItem> reports, ref int connectionCount)
	{
		if (port.Value.ValueKind != JsonValueKind.Array) { throw new ArgumentException("Invalid n8n output port."); }
		foreach (var group in port.Value.EnumerateArray())
		{
			if (group.ValueKind != JsonValueKind.Array) { throw new ArgumentException("Invalid n8n output group."); }
			foreach (var target in group.EnumerateArray())
			{
				CheckConnectionCount(++connectionCount);
				var name = N8nConditionTranslator.Text(target, "node");
				if (name is null || !ids.ContainsKey(name)) { throw new ArgumentException("Invalid n8n connection target."); }
				reports.Add(new(source, "connection", N8nImportDisposition.NeedsReview,
					$"The non-main connection to '{name}' requires manual mapping.") { Code = "N8N_CONNECTION_UNMAPPED" });
			}
		}
	}

	private static XElement CreateElement(N8nNode node, string id, bool hasIncoming, List<N8nImportReportItem> reports, IReadOnlyList<CredentialMetadata> credentials, IReadOnlySet<string> calledKeys)
	{
		var type = node.Type;
		if (((IsIfNode(node) || type == "n8n-nodes-base.switch") && HasCredentials(node.Credentials)) ||
			(node.ReviewSettings && (IsIfNode(node) || type is "n8n-nodes-base.webhook" or "n8n-nodes-base.httpRequest" or
			"n8n-nodes-base.manualTrigger" or "n8n-nodes-base.noOp" or "n8n-nodes-base.wait" or "n8n-nodes-base.switch")))
		{
			reports.Add(new(node.Name, type, N8nImportDisposition.NeedsReview, "Node execution settings require manual mapping.")
				{ Code = "N8N_NODE_SETTINGS" });
			return new XElement(Bpmn + "serviceTask", new XAttribute("id", id), new XAttribute("name", node.Name),
				new XAttribute(Vertex + "n8nType", type), new XAttribute(Vertex + "importStatus", "needsReview"));
		}
		if (type == "n8n-nodes-base.respondToWebhook" || (hasIncoming && type is "n8n-nodes-base.webhook" or "n8n-nodes-base.manualTrigger" or "n8n-nodes-base.interval" or "n8n-nodes-base.cron" or "n8n-nodes-base.scheduleTrigger"))
		{
			reports.Add(new(node.Name, type, N8nImportDisposition.NeedsReview, type == "n8n-nodes-base.respondToWebhook"
				? "The synchronous webhook response requires manual mapping." : "A trigger with incoming flow requires manual mapping.")
				{ Code = type == "n8n-nodes-base.respondToWebhook" ? "N8N_WEBHOOK_RESPONSE" : "N8N_TRIGGER_INCOMING" });
			return new XElement(Bpmn + "serviceTask", new XAttribute("id", id), new XAttribute("name", node.Name),
				new XAttribute(Vertex + "n8nType", type), new XAttribute(Vertex + "importStatus", "needsReview"));
		}
		if (type == "n8n-nodes-base.webhook")
		{
			if (HasCredentials(node.Credentials) || (node.Parameters.ValueKind != JsonValueKind.Undefined && !N8nConditionTranslator.HasOnly(node.Parameters)))
			{
				reports.Add(new(node.Name, type, N8nImportDisposition.NeedsReview, "Configure the webhook request and response settings manually.")
					{ Code = "N8N_WEBHOOK_SETTINGS" });
			}
			else
			{
				reports.Add(new(node.Name, node.Type, N8nImportDisposition.NeedsReview, "Mapped to a BPMN message start event. Configure the receiving webhook and its authentication in Vertex.") { Code = "N8N_WEBHOOK_START" });
			}
			return new XElement(Bpmn + "startEvent", new XAttribute("id", id), new XAttribute("name", node.Name), new XAttribute(Vertex + "trigger", "webhook"));
		}
		if (type == "n8n-nodes-base.httpRequest")
		{
			return CreateHttpTask(node, id, reports, credentials);
		}
		if (IsIfNode(node) || type == "n8n-nodes-base.switch")
		{
			return new XElement(Bpmn + "exclusiveGateway", new XAttribute("id", id), new XAttribute("name", node.Name));
		}

		return MapNode(node, id, reports, calledKeys);
	}

	private static XElement CreateHttpTask(N8nNode node, string id, List<N8nImportReportItem> reports, IReadOnlyList<CredentialMetadata> credentials)
	{
		var element = new XElement(Bpmn + "serviceTask", new XAttribute("id", id), new XAttribute("name", node.Name), new XAttribute(Vertex + "connector", "http"));
		var credential = ResolveCredential(node.Credentials, credentials);
		if (credential is not null)
		{
			element.Add(new XAttribute(Vertex + "credentialRef", credential.Id));
			reports.Add(new(node.Name, node.Type, N8nImportDisposition.NeedsReview, $"Linked Vertex credential '{credential.Name}'. Verify the authentication scheme before enabling the HTTP binding.") { Code = "N8N_HTTP_CREDENTIAL_LINKED" });
		}
		else if (HasCredentials(node.Credentials))
		{
			reports.Add(new(node.Name, node.Type, N8nImportDisposition.NeedsReview, "Mapped to an HTTP connector, but no matching credential exists in the selected tenant. No credential reference was imported.") { Code = "N8N_HTTP_CREDENTIAL_UNRESOLVED" });
		}
		else if (CreateHttpBinding(node, id) is { } binding)
		{
			element.Add(new XElement(Bpmn + "extensionElements", binding));
			reports.Add(new(node.Name, node.Type, N8nImportDisposition.Migrated, "Mapped the method and static URL to an executable HTTP connector.") { Code = "N8N_HTTP_BOUND" });
		}
		else
		{
			reports.Add(new(node.Name, node.Type, N8nImportDisposition.NeedsReview, "Configure the HTTP binding before execution. The method, URL or additional request options need manual mapping.") { Code = "N8N_HTTP_UNMAPPED" });
		}

		return element;
	}

	private static XElement? CreateHttpBinding(N8nNode node, string operationId)
	{
		var parameters = node.Parameters;
		if (!string.Equals(node.Type, "n8n-nodes-base.httpRequest", StringComparison.OrdinalIgnoreCase)
			|| parameters.ValueKind != JsonValueKind.Object || !TryString(parameters, "url", out var url)
			|| !Uri.TryCreate(url, UriKind.Absolute, out var endpoint) || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps)
			|| endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0 || url.Contains('{', StringComparison.Ordinal))
		{
			return null;
		}
		foreach (var option in parameters.EnumerateObject())
		{
			if ((option.Name is "method" or "requestMethod" or "url" && option.Value.ValueKind == JsonValueKind.String) ||
				(option.Name == "authentication" && option.Value.ValueKind == JsonValueKind.String && option.Value.GetString() == "none") ||
				(option.Name is "sendHeaders" or "sendBody" or "sendQuery" && option.Value.ValueKind == JsonValueKind.False) ||
				(option.Name == "options" && option.Value.ValueKind == JsonValueKind.Object && !option.Value.EnumerateObject().Any())) { continue; }
			return null;
		}
		var verb = parameters.TryGetProperty("method", out _) ? "method" : "requestMethod";
		if (verb == "method" && parameters.TryGetProperty("requestMethod", out _)) { return null; }
		var method = parameters.TryGetProperty(verb, out _) ? N8nConditionTranslator.Text(parameters, verb) : "GET";
		if (string.IsNullOrWhiteSpace(method)) { return null; }
		method = method.ToUpperInvariant();
		if (method is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE" or "HEAD")) { return null; }
		XNamespace runtime = "https://vertexbpmn.io/schema/bpmn/1.0";
		return new XElement(runtime + "connector", new XAttribute("bindingVersion", ConnectorBindingVersion.Versioned),
			new XAttribute("type", "http"), new XAttribute("operationId", operationId), new XAttribute("method", method),
			new XAttribute("endpoint", endpoint.AbsoluteUri));
	}

	private static bool IsIfNode(N8nNode node) => node.Type == "n8n-nodes-base.if";
	private static bool HasCredentials(JsonElement credentials) => credentials.ValueKind == JsonValueKind.Object && credentials.EnumerateObject().Any();

	private static CredentialMetadata? ResolveCredential(JsonElement credentials, IReadOnlyList<CredentialMetadata> available)
	{
		if (!HasCredentials(credentials))
		{
			return null;
		}

		var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var credential in credentials.EnumerateObject().Select(property => property.Value).Where(value => value.ValueKind == JsonValueKind.Object))
		{
			foreach (var key in new[] { "id", "name" })
			{
				if (credential.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
				{
					candidates.Add(value.GetString()!);
				}
			}
		}

		var matches = available.Where(item => candidates.Contains(item.Id) || candidates.Contains(item.Name)).ToArray();
		return matches.Length == 1 ? matches[0] : null;
	}

	private static bool TryString(JsonElement element, string property, out string value)
	{
		value = string.Empty;
		if (!element.TryGetProperty(property, out var candidate) || candidate.ValueKind != JsonValueKind.String)
		{
			return false;
		}

		value = candidate.GetString() ?? string.Empty;
		return !string.IsNullOrWhiteSpace(value);
	}

	private static string Sanitize(string value) => new(value.Select(character => char.IsLetterOrDigit(character) && XmlConvert.IsNCNameChar(character) ? character : '_').ToArray());
	private sealed record N8nNode(string Name, string Type, JsonElement Credentials, JsonElement Parameters, decimal? Version, string? Condition, bool ReviewSettings);
	private sealed record Workflow(string Id, string? Name, N8nNode[] Nodes, List<N8nFlow> Flows, Dictionary<string, string> NodeIds, List<N8nImportReportItem> Reports);
	private sealed record N8nFlow(string Source, string Target, string Id, int Branch);
}
