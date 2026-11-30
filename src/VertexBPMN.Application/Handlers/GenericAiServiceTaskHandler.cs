using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry.Trace;
using VertexBPMN.Domain.Exceptions;
using VertexBPMN.Domain.Interfaces;

namespace VertexBPMN.Application.Handlers;

/// <summary>Dispatches generic BPMN service tasks to the configured AI provider.</summary>
public sealed class GenericAiServiceTaskHandler : IServiceTaskHandler
{
	private readonly AIServiceTaskHandler _providers;
	private readonly string? _boundProvider;

	public GenericAiServiceTaskHandler(HttpClient httpClient, ILogger<GenericAiServiceTaskHandler> logger, TracerProvider tracerProvider)
		: this(new AIServiceTaskHandler(NullLogger<AIServiceTaskHandler>.Instance, httpClient, tracerProvider))
	{
		ArgumentNullException.ThrowIfNull(logger);
	}

	internal GenericAiServiceTaskHandler(AIServiceTaskHandler providers, string? boundProvider = null)
	{
		_providers = providers;
		_boundProvider = boundProvider;
	}

	internal GenericAiServiceTaskHandler ForProvider(string provider) => new(_providers, provider);

	public Task ExecuteAsync(IDictionary<string, string> attributes, IDictionary<string, object> variables, CancellationToken ct = default)
	{
		ct.ThrowIfCancellationRequested();
		attributes.TryGetValue("ai:provider", out var requested);
		if (_boundProvider != null && requested != null && !string.Equals(_boundProvider, requested, StringComparison.OrdinalIgnoreCase))
		{
			throw new ServiceTaskExecutionException("The requested AI provider conflicts with this service task alias.");
		}
		var provider = (_boundProvider ?? requested)?.ToLowerInvariant();
		if (provider is not ("openai" or "anthropic" or "gemini" or "google" or "cohere" or "huggingface" or "ollama" or "local" or "custom"))
		{
			throw new ServiceTaskExecutionException("A configured AI provider is required for this generic service task.");
		}
		var effective = new Dictionary<string, string>(attributes, StringComparer.Ordinal) { ["ai:provider"] = provider };
		effective.Remove("ai:mcpIntegration");
		effective.Remove("ai:contextEnrichment");
		return _providers.ExecuteAsync(effective, variables, ct);
	}
}
