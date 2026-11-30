using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using VertexBPMN.Domain.Model.Bpmn;
using VertexBPMN.Engine.Parsing;

namespace VertexBPMN.Engine.Ecosystem;

/// <summary>
/// Streaming BPMN parser for extremely large files.
/// Uses SAX-style parsing to reduce memory footprint.
/// </summary>
public sealed class BpmnStreamingParser(BpmnParserOptions options, ILogger<BpmnStreamingParser>? logger = null)
{
	private readonly BpmnParserOptions _options = options ?? throw new ArgumentNullException(nameof(options));
	private readonly ILogger<BpmnStreamingParser>? _logger = logger;

	public BpmnStreamingParser() : this(new BpmnParserOptions(), Microsoft.Extensions.Logging.Abstractions.NullLogger<BpmnStreamingParser>.Instance)
	{
	}

	/// <summary>
	/// Parses BPMN XML using streaming approach for large files.
	/// </summary>
	public async Task<BpmnModel> ParseAsync(string xml, CancellationToken cancellationToken = default)
	{
		// For files smaller than threshold, use standard parser
		if (xml.Length < _options.StreamingThreshold)
		{
			var standardParser = new BpmnParser(_options);
			return await standardParser.ParseAsync(xml, cancellationToken);
		}

		using var stringReader = new StringReader(xml);
		return await ParseStreamAsync(stringReader, cancellationToken);
	}

	/// <summary>
	/// Parses BPMN XML from a stream using SAX-style approach.
	/// </summary>
	public async Task<BpmnModel> ParseStreamAsync(Stream xmlStream, CancellationToken cancellationToken = default)
	{
		using var streamReader = new StreamReader(xmlStream);
		return await ParseStreamAsync(streamReader, cancellationToken);
	}

	/// <summary>
	/// Core streaming parse implementation.
	/// </summary>
	private async Task<BpmnModel> ParseStreamAsync(TextReader xmlReader, CancellationToken cancellationToken = default)
	{
		if (_logger?.IsEnabled(LogLevel.Debug) == true)
		{
			_logger.LogDebug("Starting streaming BPMN parse with chunk size {ChunkSize} bytes", _options.StreamingChunkSize);
		}

		var streamingContext = new StreamingParseContext();

		// Use XmlReader for streaming XML processing
		var xmlReaderSettings = new XmlReaderSettings
		{
			DtdProcessing = DtdProcessing.Prohibit,
			XmlResolver = null,
			Async = true,
			CloseInput = false
		};

		using var xmlReader2 = XmlReader.Create(xmlReader, xmlReaderSettings);

		while (await xmlReader2.ReadAsync())
		{
			cancellationToken.ThrowIfCancellationRequested();

			if (xmlReader2.NodeType == XmlNodeType.Element)
			{
				await ProcessElementAsync(xmlReader2, streamingContext, cancellationToken);
			}
			else if (xmlReader2.NodeType == XmlNodeType.EndElement && xmlReader2.Depth == 1 && xmlReader2.LocalName == "process")
			{
				streamingContext.CurrentProcessId = null;
			}
			else if (xmlReader2.NodeType == XmlNodeType.EndElement
				&& xmlReader2.LocalName is "subProcess" or "adHocSubProcess" or "transaction"
				&& streamingContext.ScopeIds.Count > 0)
			{
				streamingContext.ScopeIds.Pop();
			}
		}

		// Build final model from streamed components
		var model = BuildModelFromStreamingContext(streamingContext);

		if (_logger?.IsEnabled(LogLevel.Debug) == true)
		{
			_logger.LogDebug("Streaming parse completed: {ElementCount} elements processed",
				streamingContext.TotalElementsProcessed);
		}

		return model;
	}

	private async Task ProcessElementAsync(XmlReader reader, StreamingParseContext context, CancellationToken cancellationToken)
	{
		var localName = reader.LocalName;

		if (reader.Depth == 0)
		{
			context.ModelNamespace = reader.NamespaceURI;
			context.TargetNamespace = reader.GetAttribute("targetNamespace");
			return;
		}
		if (reader.Depth == 1 && reader.NamespaceURI == context.ModelNamespace && BpmnCallableDocument.IsCallableType(localName))
		{
			await ReadDeclarationAsync(reader, context, cancellationToken);
			return;
		}
		if (localName == "externalTask")
		{
			throw new InvalidOperationException("external_task_invalid_owner");
		}
		if (context.CurrentProcessId == null || reader.NamespaceURI != context.ModelNamespace)
		{
			return;
		}

		// Process known BPMN elements
		switch (localName)
		{
			case "startEvent":
			case "endEvent":
			case "intermediateCatchEvent":
			case "intermediateThrowEvent":
			case "boundaryEvent":
				await ProcessEventElementAsync(reader, context, cancellationToken);
				break;

			case var taskType when taskType.EndsWith("Task", StringComparison.OrdinalIgnoreCase):
			case "callActivity":
				await ProcessTaskElementAsync(reader, context, cancellationToken);
				break;

			case var gatewayType when gatewayType.EndsWith("Gateway", StringComparison.OrdinalIgnoreCase):
				await ProcessGatewayElementAsync(reader, context, cancellationToken);
				break;

			case "sequenceFlow":
				await ProcessSequenceFlowElementAsync(reader, context, cancellationToken);
				break;

			case "subProcess":
			case "adHocSubProcess":
			case "transaction":
				await ProcessSubprocessElementAsync(reader, context, cancellationToken);
				break;
		}

		context.TotalElementsProcessed++;
	}

	private async Task ReadDeclarationAsync(XmlReader reader, StreamingParseContext context, CancellationToken cancellationToken)
	{
		if (reader.LocalName == "process")
		{
			var id = reader.GetAttribute("id") ?? string.Empty;
			var name = reader.GetAttribute("name");
			if (context.ProcessId == null)
			{
				context.ProcessId = id;
				context.Name = name ?? string.Empty;
			}
			context.CurrentProcessId = reader.IsEmptyElement ? null : id;
			if (id.Length > 0)
			{
				context.CallableElements.Add(new BpmnCallableElement(id, reader.LocalName, name));
			}
			return;
		}

		var declaration = await ReadElementAsync(reader, cancellationToken);
		if (declaration.Attribute("id") != null)
		{
			context.CallableElements.Add(new BpmnParser(_options).ReadCallableElement(declaration));
		}
	}

	private static async Task ProcessEventElementAsync(XmlReader reader, StreamingParseContext context, CancellationToken cancellationToken)
	{
		var id = reader.GetAttribute("id") ?? string.Empty;
		var type = reader.LocalName;
		var name = reader.GetAttribute("name");

		if (!string.IsNullOrEmpty(id))
		{
			// Read the full element for event definitions processing
			var element = await ReadElementAsync(reader, cancellationToken);
			var definitions = ParseEventDefinitions(element);

			context.Events.Add(new BpmnEvent(id, type, definitions, context.ScopeIds.TryPeek(out var scope) ? scope : null,
				name != null ? new Dictionary<string, string>(StringComparer.Ordinal) { ["name"] = name } : null) { ProcessId = context.CurrentProcessId });
		}
	}

	private async Task ProcessTaskElementAsync(XmlReader reader, StreamingParseContext context, CancellationToken cancellationToken)
	{
		var id = reader.GetAttribute("id") ?? string.Empty;

		if (!string.IsNullOrEmpty(id))
		{
			// Materialize only this activity, not the entire document. Reuse canonical
			// task parsing so external mappings, loops and namespace validation cannot drift.
			var calledNamespace = BpmnCallableDocument.GetPrefixNamespace(reader.GetAttribute("calledElement"), reader.LookupNamespace);
			var element = await ReadElementAsync(reader, cancellationToken);
			var ns = element.Name.Namespace;
			var wrapper = new XElement(ns + "definitions",
				new XElement(ns + "process", new XAttribute("id", context.CurrentProcessId!), element));
			var parsed = await new BpmnParser(new BpmnParserOptions { EnableStreamingParse = false })
				.ParseAsync(wrapper.ToString(SaveOptions.DisableFormatting), cancellationToken);
			var task = (parsed.Tasks ?? []).Single();
			context.Tasks.Add(task with
			{
				SubprocessId = context.ScopeIds.TryPeek(out var scope) ? scope : null,
				CalledElementNamespace = calledNamespace
			});
		}
	}

	private static Task ProcessGatewayElementAsync(XmlReader reader, StreamingParseContext context, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var id = reader.GetAttribute("id") ?? string.Empty;
		var type = reader.LocalName;
		var defaultFlow = reader.GetAttribute("default");

		if (!string.IsNullOrEmpty(id))
		{
			context.Gateways.Add(new BpmnGateway(id, type, defaultFlow, context.ScopeIds.TryPeek(out var scope) ? scope : null, null) { ProcessId = context.CurrentProcessId });
		}
		return Task.CompletedTask;
	}

	private static async Task ProcessSequenceFlowElementAsync(XmlReader reader, StreamingParseContext context, CancellationToken cancellationToken)
	{
		var id = reader.GetAttribute("id") ?? string.Empty;
		var sourceRef = reader.GetAttribute("sourceRef") ?? string.Empty;
		var targetRef = reader.GetAttribute("targetRef") ?? string.Empty;
		var name = reader.GetAttribute("name");

		if (!string.IsNullOrEmpty(id))
		{
			// Read condition expression if present
			string? conditionExpression = null;
			if (!reader.IsEmptyElement)
			{
				var element = await ReadElementAsync(reader, cancellationToken);
				var conditionElement = element.Element(element.Name.Namespace + "conditionExpression");
				conditionExpression = conditionElement?.Value;
			}

			var extensions = name != null ? new Dictionary<string, string>(StringComparer.Ordinal) { ["name"] = name } : null;
			context.SequenceFlows.Add(new BpmnSequenceFlow(id, sourceRef, targetRef, false, conditionExpression, context.ScopeIds.TryPeek(out var scope) ? scope : null, extensions, null) { ProcessId = context.CurrentProcessId });
		}
	}

	private static Task ProcessSubprocessElementAsync(XmlReader reader, StreamingParseContext context, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var id = reader.GetAttribute("id") ?? string.Empty;
		var triggeredByEvent = reader.GetAttribute("triggeredByEvent") == "true";
		var transaction = reader.GetAttribute("transaction") == "true";

		if (!string.IsNullOrEmpty(id))
		{
			context.Subprocesses.Add(new BpmnSubprocess(id, triggeredByEvent, transaction || reader.LocalName == "transaction", null, context.ScopeIds.TryPeek(out var scope) ? scope : null, null) { ProcessId = context.CurrentProcessId });
			if (!reader.IsEmptyElement)
			{
				context.ScopeIds.Push(id);
			}
		}
		return Task.CompletedTask;
	}

	private static async Task<XElement> ReadElementAsync(XmlReader reader, CancellationToken cancellationToken)
	{
		// ReadSubtree leaves the parent on this element's end tag; the outer loop
		// must not skip the immediately following sibling (XElement.ReadFrom does).
		using var subtree = reader.ReadSubtree();
		var element = await XElement.LoadAsync(subtree, LoadOptions.PreserveWhitespace, cancellationToken);
		ExternalTaskValidation.ValidateXml(new XDocument(new XElement(element)));
		return element;
	}


	private static List<EventDefinition> ParseEventDefinitions(XElement eventElement)
	{
		// Reuse existing event definition parsing logic
		var definitions = new List<EventDefinition>();
		var ns = eventElement.Name.Namespace;

		foreach (var childElement in eventElement.Elements())
		{
			switch (childElement.Name.LocalName)
			{
				case "timerEventDefinition":
					var timeDate = childElement.Element(ns + "timeDate")?.Value;
					var timeDuration = childElement.Element(ns + "timeDuration")?.Value;
					var timeCycle = childElement.Element(ns + "timeCycle")?.Value;
					definitions.Add(new TimerEventDefinition(timeDate, timeDuration, timeCycle));
					break;

				case "messageEventDefinition":
					var messageRef = childElement.Attribute("messageRef")?.Value ?? string.Empty;
					var correlationKey = childElement.Attribute("correlationKey")?.Value;
					definitions.Add(new MessageEventDefinition(messageRef, correlationKey));
					break;

					// Add other event definition types as needed
			}
		}

		return definitions;
	}

	private static BpmnModel BuildModelFromStreamingContext(StreamingParseContext context)
	{
		// Build the final BPMN model from streaming context
		return new BpmnModel(
			ProcessId: context.ProcessId ?? string.Empty,
			Name: context.Name,
			Events: context.Events,
			Gateways: context.Gateways,
			Subprocesses: context.Subprocesses,
			SequenceFlows: context.SequenceFlows,
			Tasks: context.Tasks,
			DataObjects: [],
			DataObjectReferences: [],
			DataStores: [],
			DataStoreReferences: [],
			Properties: [],
			ActivityIo: [],
			Messages: [],
			Signals: [],
			Errors: [],
			Escalations: [],
			Diagnostics: [],
			Shapes: null,
			Edges: null,
			Participants: [],
			Lanes: [],
			MessageFlows: [],
			TextAnnotations: [],
			Associations: [],
			Groups: [],
			Activities: context.Tasks.Cast<object>().Concat(context.Subprocesses),
			RawMetadata: null
		)
		{
			TargetNamespace = context.TargetNamespace,
			CallableElements = context.CallableElements
		};
	}

	/// <summary>
	/// Internal context for streaming parse operations.
	/// </summary>
	private sealed class StreamingParseContext
	{
		public string? ModelNamespace { get; set; }
		public string? TargetNamespace { get; set; }
		public string? ProcessId { get; set; }
		public string? CurrentProcessId { get; set; }
		public List<BpmnCallableElement> CallableElements { get; } = [];
		public string Name { get; set; } = string.Empty;
		public List<BpmnEvent> Events { get; } = [];
		public List<BpmnTask> Tasks { get; } = [];
		public List<BpmnGateway> Gateways { get; } = [];
		public List<BpmnSubprocess> Subprocesses { get; } = [];
		public List<BpmnSequenceFlow> SequenceFlows { get; } = [];
		public Stack<string> ScopeIds { get; } = new();
		public int TotalElementsProcessed { get; set; }
	}
}
