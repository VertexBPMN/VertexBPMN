using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using VertexBPMN.Domain.Interfaces;

namespace VertexBPMN.Application.Import;

public sealed class N8nWorkflowImporter : IN8nWorkflowImporter
{
	private static readonly XNamespace Bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
	private static readonly XNamespace BpmnDi = "http://www.omg.org/spec/BPMN/20100524/DI";
	private static readonly XNamespace Dc = "http://www.omg.org/spec/DD/20100524/DC";
	private static readonly XNamespace Di = "http://www.omg.org/spec/DD/20100524/DI";
	private static readonly XNamespace Vertex = "https://vertexbpmn.dev/schema/1.0";

	public N8nImportResult Import(string workflowJson) => Import(workflowJson, []);

	public N8nImportResult Import(string workflowJson, IReadOnlyList<CredentialMetadata> credentials)
	{
		using var document = JsonDocument.Parse(workflowJson);
		var root = document.RootElement;
		var workflowName = root.TryGetProperty("name", out var name) ? name.GetString() : null;
		var nodes = root.TryGetProperty("nodes", out var nodeArray) && nodeArray.ValueKind == JsonValueKind.Array
			? nodeArray.EnumerateArray().Select(ParseNode).ToArray()
			: throw new ArgumentException("An n8n workflow must contain a nodes array.", nameof(workflowJson));
		if (nodes.Length == 0)
		{
			throw new ArgumentException("An n8n workflow must contain at least one node.", nameof(workflowJson));
		}

		var reports = new List<N8nImportReportItem>();
		var ids = nodes.ToDictionary(node => node.Name, node => $"n8n_{Sanitize(node.Name)}", StringComparer.Ordinal);
		var outgoing = ParseConnections(root, ids);
		var processId = $"n8n_{Sanitize(workflowName ?? "workflow")}";
		var process = BuildProcess(processId, workflowName, nodes, outgoing, ids, reports, credentials);

		var definitions = new XDocument(new XElement(
			Bpmn + "definitions",
			new XAttribute(XNamespace.Xmlns + "bpmndi", BpmnDi),
			new XAttribute(XNamespace.Xmlns + "dc", Dc),
			new XAttribute(XNamespace.Xmlns + "di", Di),
			new XAttribute(XNamespace.Xmlns + "vertex", Vertex),
			new XAttribute("targetNamespace", "https://vertexbpmn.dev/import/n8n"),
			process,
			CreateDiagram(process, processId)));
		return new N8nImportResult(definitions.ToString(SaveOptions.DisableFormatting), reports);
	}

	private static XElement BuildProcess(string processId, string? workflowName, N8nNode[] nodes, List<N8nFlow> outgoing, Dictionary<string, string> ids, List<N8nImportReportItem> reports, IReadOnlyList<CredentialMetadata> credentials)
	{
		var process = new XElement(Bpmn + "process", new XAttribute("id", processId), new XAttribute("name", workflowName ?? "Imported n8n workflow"), new XAttribute("isExecutable", "true"));

		foreach (var node in nodes)
		{
			var element = CreateElement(node, ids[node.Name], reports, credentials);
			foreach (var flow in outgoing.Where(flow => flow.Source == node.Name))
			{
				element.Add(new XElement(Bpmn + "outgoing", flow.Id));
			}

			if (!outgoing.Any(flow => flow.Source == node.Name))
			{
				element.Add(new XElement(Bpmn + "outgoing", $"end_flow_{Sanitize(node.Name)}"));
			}

			process.Add(element);
		}

		foreach (var flow in outgoing)
		{
			var sequenceFlow = new XElement(Bpmn + "sequenceFlow", new XAttribute("id", flow.Id), new XAttribute("sourceRef", ids[flow.Source]), new XAttribute("targetRef", ids[flow.Target]));
			var source = nodes.Single(node => node.Name == flow.Source);
			if (IsIfNode(source) && flow.Branch == 0 && TryTranslateIfCondition(source.Parameters, out var condition))
			{
				sequenceFlow.Add(new XElement(Bpmn + "conditionExpression", new XCData(condition)));
			}

			process.Add(sequenceFlow);
		}

		AddGatewayConditions(process, nodes, outgoing, ids, reports);

		foreach (var terminalName in nodes.Where(node => !outgoing.Any(flow => flow.Source == node.Name)).Select(node => node.Name))
		{
			var endId = $"end_{Sanitize(terminalName)}";
			process.Add(new XElement(Bpmn + "endEvent", new XAttribute("id", endId), new XAttribute("name", $"End {terminalName}"), new XElement(Bpmn + "incoming", $"end_flow_{Sanitize(terminalName)}")));
			process.Add(new XElement(Bpmn + "sequenceFlow", new XAttribute("id", $"end_flow_{Sanitize(terminalName)}"), new XAttribute("sourceRef", ids[terminalName]), new XAttribute("targetRef", endId)));
		}

		return process;
	}

	private static void AddGatewayConditions(XElement process, N8nNode[] nodes, List<N8nFlow> outgoing, Dictionary<string, string> ids, List<N8nImportReportItem> reports)
	{
		foreach (var ifNode in nodes.Where(IsIfNode))
		{
			var branches = outgoing.Where(flow => flow.Source == ifNode.Name).OrderBy(flow => flow.Branch).ToArray();
			var gateway = process.Elements(Bpmn + "exclusiveGateway").SingleOrDefault(element => (string?)element.Attribute("id") == ids[ifNode.Name]);
			if (gateway is null)
			{
				continue;
			}

			if (TryTranslateIfCondition(ifNode.Parameters, out _))
			{
				if (branches.FirstOrDefault(flow => flow.Branch > 0) is { } fallback)
				{
					gateway.SetAttributeValue("default", fallback.Id);
				}

				reports.Add(new(ifNode.Name, ifNode.Type, N8nImportDisposition.Migrated, "Mapped to an exclusive gateway with a translated condition and default branch."));
			}
			else
			{
				reports.Add(new(ifNode.Name, ifNode.Type, N8nImportDisposition.NeedsReview, "Mapped to an exclusive gateway, but its condition could not be translated. Configure outgoing BPMN conditions manually."));
			}
		}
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

	private static N8nNode ParseNode(JsonElement node) => new(
		node.TryGetProperty("name", out var name) ? name.GetString() ?? "unnamed" : "unnamed",
		node.TryGetProperty("type", out var type) ? type.GetString() ?? "unknown" : "unknown",
		node.TryGetProperty("credentials", out var credentials) ? credentials : default,
		node.TryGetProperty("parameters", out var parameters) ? parameters : default);

	private static List<N8nFlow> ParseConnections(JsonElement root, Dictionary<string, string> ids)
	{
		if (!root.TryGetProperty("connections", out var connections) || connections.ValueKind != JsonValueKind.Object)
		{
			return [];
		}

		var flows = new List<N8nFlow>();
		var index = 0;
		foreach (var source in connections.EnumerateObject())
		{
			if (!ids.ContainsKey(source.Name) || !source.Value.TryGetProperty("main", out var main) || main.ValueKind != JsonValueKind.Array)
			{
				continue;
			}

			var branchIndex = -1;
			foreach (var branch in main.EnumerateArray())
			{
				branchIndex++;
				if (branch.ValueKind != JsonValueKind.Array)
				{
					continue;
				}

				foreach (var target in branch.EnumerateArray())
				{
					if (target.TryGetProperty("node", out var targetName) && targetName.GetString() is { } value && ids.ContainsKey(value))
					{
						flows.Add(new N8nFlow(source.Name, value, $"flow_{++index}", branchIndex));
					}
				}
			}
		}
		return flows;
	}

	private static XElement CreateElement(N8nNode node, string id, List<N8nImportReportItem> reports, IReadOnlyList<CredentialMetadata> credentials)
	{
		var type = node.Type.ToLowerInvariant();
		if (type.Contains("webhook", StringComparison.Ordinal))
		{
			reports.Add(new(node.Name, node.Type, N8nImportDisposition.Migrated, "Mapped to a BPMN message start event."));
			return new XElement(Bpmn + "startEvent", new XAttribute("id", id), new XAttribute("name", node.Name), new XAttribute(Vertex + "trigger", "webhook"));
		}
		if (type.Contains("httprequest", StringComparison.Ordinal))
		{
			var element = new XElement(Bpmn + "serviceTask", new XAttribute("id", id), new XAttribute("name", node.Name), new XAttribute(Vertex + "connector", "http"));
			var credential = ResolveCredential(node.Credentials, credentials);
			if (credential is not null)
			{
				element.Add(new XAttribute(Vertex + "credentialRef", credential.Id));
				reports.Add(new(node.Name, node.Type, N8nImportDisposition.NeedsReview, $"Linked Vertex credential '{credential.Name}'. Verify the authentication scheme before enabling the HTTP binding."));
			}
			else if (HasCredentials(node.Credentials))
			{
				reports.Add(new(node.Name, node.Type, N8nImportDisposition.NeedsReview, "Mapped to an HTTP connector, but no matching credential exists in the selected tenant. No credential reference was imported."));
			}
			else if (CreateHttpBinding(node, id) is { } binding)
			{
				element.Add(new XElement(Bpmn + "extensionElements", binding));
				reports.Add(new(node.Name, node.Type, N8nImportDisposition.Migrated, "Mapped the method and static URL to an executable HTTP connector."));
			}
			else
			{
				reports.Add(new(node.Name, node.Type, N8nImportDisposition.NeedsReview, "Configure the HTTP binding before execution. The method, URL or additional request options need manual mapping."));
			}

			return element;
		}
		if (IsIfNode(node))
		{
			return new XElement(Bpmn + "exclusiveGateway", new XAttribute("id", id), new XAttribute("name", node.Name));
		}

		reports.Add(new(node.Name, node.Type, N8nImportDisposition.Unsupported, "Unsupported n8n node retained as a marked service task."));
		return new XElement(Bpmn + "serviceTask", new XAttribute("id", id), new XAttribute("name", node.Name), new XAttribute(Vertex + "n8nType", node.Type), new XAttribute(Vertex + "importStatus", "unsupported"));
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
		if (!TryString(parameters, "method", out var method) && !TryString(parameters, "requestMethod", out method)) { method = "GET"; }
		method = method.ToUpperInvariant();
		if (method is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE" or "HEAD")) { return null; }
		XNamespace runtime = "https://vertexbpmn.io/schema/bpmn/1.0";
		return new XElement(runtime + "connector", new XAttribute("bindingVersion", ConnectorBindingVersion.Versioned),
			new XAttribute("type", "http"), new XAttribute("operationId", operationId), new XAttribute("method", method),
			new XAttribute("endpoint", endpoint.AbsoluteUri));
	}

	private static bool IsIfNode(N8nNode node) => node.Type.EndsWith(".if", StringComparison.OrdinalIgnoreCase);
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

	private static bool TryTranslateIfCondition(JsonElement parameters, out string expression)
	{
		expression = string.Empty;
		if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("conditions", out var conditions) || conditions.ValueKind != JsonValueKind.Object)
		{
			return false;
		}

		foreach (var group in conditions.EnumerateObject().Select(property => property.Value).Where(value => value.ValueKind == JsonValueKind.Array))
		{
			var condition = group.EnumerateArray().FirstOrDefault(value => value.ValueKind == JsonValueKind.Object);
			if (condition.ValueKind != JsonValueKind.Object || !TryString(condition, "value1", out var value1) || !TryString(condition, "operation", out var operation) || !TryString(condition, "value2", out var value2))
			{
				continue;
			}

			var variable = NormalizeN8nJsonReference(value1);
			var token = operation.ToLowerInvariant() switch { "equals" or "equal" => "==", "notequals" or "notequal" => "!=", "larger" or "greaterthan" => ">", "smaller" or "lessthan" => "<", "largerequal" or "greaterorequal" => ">=", "smallerequal" or "lessorequal" => "<=", _ => null };
			if (token is null || string.IsNullOrWhiteSpace(variable))
			{
				continue;
			}

			expression = $"{variable} {token} {JsonSerializer.Serialize(value2)}";
			return true;
		}
		return false;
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

	private static string NormalizeN8nJsonReference(string value)
	{
		var trimmed = value.Trim();
		const string prefix = "={{ $json.";
		const string suffix = " }}";
		if (trimmed.StartsWith(prefix, StringComparison.Ordinal) && trimmed.EndsWith(suffix, StringComparison.Ordinal))
		{
			return trimmed[prefix.Length..^suffix.Length].Replace('.', '_');
		}

		return trimmed.All(character => char.IsLetterOrDigit(character) || character is '_' or '.') ? trimmed.Replace('.', '_') : string.Empty;
	}

	private static string Sanitize(string value) => new(value.Select(character => char.IsLetterOrDigit(character) ? character : '_').ToArray());
	private sealed record N8nNode(string Name, string Type, JsonElement Credentials, JsonElement Parameters);
	private sealed record N8nFlow(string Source, string Target, string Id, int Branch);
}
