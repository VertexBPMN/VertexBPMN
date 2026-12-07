#nullable enable
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using VertexBPMN.Application.Connectors;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Engine.Configuration;
using VertexBPMN.Engine.Execution;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Engine.Parsing;
using VertexBPMN.Infrastructure.AiModels;

namespace VertexBPMN.Engine;

/// <summary>
/// Extension module to register all engine service implementations in this project.
/// Chooses persistent or in-memory variants where both exist (persistent first).
/// </summary>
public static class EngineModule
{
	/// <summary>
	/// Registers engine services into the DI container.
	/// </summary>
	/// <param name="services">Service collection.</param>
	/// <param name="configuration">Application configuration available to registered engine factories.</param>
	public static IServiceCollection AddEngineServices(this IServiceCollection services, IConfiguration configuration)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(configuration);
		// Shared singleton/event sink;
		services.AddScoped<IDmnEngine, DmnEngine>();
		services.AddScoped<IDmnParser, DmnParser>();
		services.AddScoped<ICmmnParser, CmmnParser>();
		services.AddScoped<IBpmnParser, BpmnParser>();
		services.AddScoped<IWorkerNodeManager, PersistentWorkerNodeManager>();
		services.AddScoped<ProcessEngine>();
		services.AddScoped<DistributedProcessEngine>();
		services.AddScoped<IDistributedProcessEngine>(provider =>
			provider.GetRequiredService<DistributedProcessEngine>());
		services.AddScoped<ICaseExecutionRuntime, PersistentCaseExecutionRuntime>();
		AddPersistentProcessRuntime(services);
		services.AddScoped<ISimulationService, DeterministicSimulationService>();
		services.TryAddSingleton<IConnectorNetworkTransport, ConnectorNetworkTransport>();
		services.TryAddSingleton(provider => new AiModelEndpointValidator(configuration, provider.GetRequiredService<IConnectorNetworkTransport>()));
		services.AddScoped<AiModelUsagePolicy>();
		services.AddOptions<ModelingOptions>().Bind(configuration.GetSection("AiModeling"))
			.Validate(o => o.MaxRepairAttempts is >= 0 and <= 10 && o.GenerationTimeout > TimeSpan.Zero &&
				o.MaxDescriptionLength > 0 && o.MaxResponseBytes > 0 && o.GenerationsPerHour > 0, "Ungültige Modellierungsgrenzen.");
		services.AddHttpClient<OllamaModelingClient>(nameof(IModelingLlmClient))
			.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, CheckCertificateRevocationList = true });
		services.AddScoped<ModelingLlmScope>();
		services.AddScoped<IModelingLlmClient, RegistryModelingLlmClient>();
		services.AddScoped<AiModelProviderFactory>();
		foreach (var kind in new[] { "LocalEndpoint", "ApiKey" })
		{
			services.AddKeyedSingleton<HttpClient>(kind, (provider, _) =>
				new HttpClient(provider.GetRequiredService<AiModelEndpointValidator>().CreateHandler(kind)) { Timeout = Timeout.InfiniteTimeSpan });
		}
		services.TryAddSingleton(configuration.GetSection("AiModeling:XmlLimits").Get<ModelingXmlLimits>() ?? new ModelingXmlLimits());
		services.AddScoped(provider =>
		{
			// Generated IDs and task names are untrusted. Keep them out of runtime simulation telemetry.
			var parser = new BpmnParser();
			var rehearsal = new DeterministicSimulationService(parser, NullLogger<DeterministicSimulationService>.Instance);
			return new ProcessModelValidator(parser, rehearsal, provider.GetRequiredService<ModelingXmlLimits>());
		});
		services.AddScoped<ProcessDiagramLayout>();
		services.AddScoped<ProcessModelEditor>();
		services.AddScoped<ProcessDraftGenerator>();
		services.TryAddSingleton(TimeProvider.System);
		services.TryAddSingleton<DraftAuditDelivery>();
		services.AddScoped<ProcessModelDraftService>();
		services.AddScoped<ProcessModelingQueries>();
		services.AddScoped<ProcessModelChanges>();
		services.AddScoped<ProcessModelAnalysis>();
		services.AddScoped<IProcessEngine>(provider =>
			ProcessEngineFactory.CreateFromConfiguration(provider));
		return services;
	}

	private static void AddPersistentProcessRuntime(IServiceCollection services)
	{
		services.AddScoped<PersistentProcessExecutionRuntime>();
		services.AddScoped<IProcessExecutionRuntime>(provider => provider.GetRequiredService<PersistentProcessExecutionRuntime>());
		services.AddScoped<ITimerStartDispatcher, TimerStartDispatcher>();
	}
}
