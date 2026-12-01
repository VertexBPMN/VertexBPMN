#nullable enable
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using VertexBPMN.Application.Configuration;
using VertexBPMN.Application.Extensions;
using VertexBPMN.Application.Import;
using VertexBPMN.Application.Offline;
using VertexBPMN.Application.PersonalTasks;
using VertexBPMN.Domain.Interfaces;
namespace VertexBPMN.Application;

/// <summary>
/// Extension module to register all engine service implementations in this project.
/// Chooses persistent or in-memory variants where both exist (persistent first).
/// </summary>
public static class ApplicationModule
{
	/// <summary>
	/// Registers engine services into the DI container.
	/// </summary>
	/// <param name="services">Service collection.</param>
	/// <param name="configuration">Application configuration, including provider and operational mode selection.</param>
	public static IServiceCollection AddApplicationServices(this IServiceCollection services, IConfiguration configuration)
	{
		services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<VertexBPMN.SourceControl.Abstractions.SourceControlOptions>,
			SourceControl.SourceControlOptionsValidator>();
		services.AddOptions<VertexBPMN.SourceControl.Abstractions.SourceControlOptions>()
			.Bind(configuration.GetSection(VertexBPMN.SourceControl.Abstractions.SourceControlOptions.SectionName))
			.PostConfigure(options => options.IdentityAuthority ??= configuration["Jwt:Authority"]?.TrimEnd('/'))
			.ValidateOnStart();
		services.AddScoped<SourceControl.SourceControlCredentialResolver>();
		var dependencies = new DependencyOptions();
		configuration.GetSection("Dependencies").Bind(dependencies);
		var productionMode = string.Equals(configuration["OperationalMode"], "Production", StringComparison.OrdinalIgnoreCase)
							 || string.Equals(configuration["ASPNETCORE_ENVIRONMENT"], "Production", StringComparison.OrdinalIgnoreCase)
							 || string.Equals(configuration["OperationalMode"], "Stage", StringComparison.OrdinalIgnoreCase)
							 || string.Equals(configuration["ASPNETCORE_ENVIRONMENT"], "Staging", StringComparison.OrdinalIgnoreCase);
		services.AddSingleton(dependencies);
		RegisterCoreServices(services, configuration);
		RegisterOptionalServices(services, dependencies, productionMode);
		services.AddScoped<ISemanticValidationService, SemanticValidationService>();
		services.AddSingleton<IIdentityService, IdentityService>();
		services.AddSingleton<IHostedService, JobExecutorService>();
		services.AddServiceTaskHandlers(configuration);
		return services;
	}

	private static void RegisterCoreServices(IServiceCollection services, IConfiguration configuration)
	{
		services.AddSingleton<ISecretProvider, ConfigurationSecretProvider>();
		services.AddScoped<ProcessMiningEventSink>();
		services.AddHttpClient("webhooks", client =>
		{
			client.Timeout = TimeSpan.FromSeconds(10);
		});
		services.AddScoped<IProcessMiningEventSink>(sp => new Messaging.WebhookEventSink(
			sp.GetRequiredService<ProcessMiningEventSink>(),
			sp.GetRequiredService<IHttpClientFactory>(),
			configuration,
			sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Messaging.WebhookEventSink>>()));

		services.AddScoped<IRepositoryService, RepositoryService>();
		services.AddScoped<IWorkflowTriggerService, WorkflowTriggerService>();
		services.AddScoped<IRuntimeService, RuntimeService>();
		services.AddScoped<TaskService>();
		services.AddScoped<ITaskService>(sp => sp.GetRequiredService<TaskService>());
		services.AddScoped<ITaskCompletionService>(sp => sp.GetRequiredService<TaskService>());
		services.AddScoped<IOfflineCompletionReplayService, OfflineCompletionReplayService>();
		services.AddScoped<IPersonalTaskService, PersonalTaskService>();
		services.AddScoped<IHistoryService, HistoryService>();
		services.AddScoped<IManagementService, ManagementService>();
		services.AddSingleton<DmnDecisionGraphCache>();
		services.AddScoped<IDecisionService, DecisionService>();
		services.AddScoped<IIncidentService, IncidentService>();
		services.AddScoped<IProcessMigrationService, ProcessMigrationService>();
		services.AddOptions<N8nImportLimits>()
			.Bind(configuration.GetSection("N8nImport"))
			.Validate(o => o.MaxBytes > 0 && o.MaxNodes > 0 && o.MaxDepth > 0 && o.MaxConnections > 0 && o.MaxLabelLength > 0, "Import limits must be positive.")
			.ValidateOnStart();
		services.AddSingleton<IN8nWorkflowImporter, N8nWorkflowImporter>();
		services.AddSingleton<IOpenApiConnectorTemplateImporter, OpenApiConnectorTemplateImporter>();
		services.AddScoped<IPollingTriggerService, PollingTriggerService>();
		services.AddScoped<IRecordedOutputReplayService, RecordedOutputReplayService>();
		services.AddScoped<PollingTriggerPoller>();
		services.AddScoped<IPollingTriggerService, PollingTriggerService>();
		services.AddScoped<PollingTriggerPoller>();
	}

	private static void RegisterOptionalServices(IServiceCollection services, DependencyOptions dependencies, bool productionMode)
	{
		if (dependencies.Mcp.Enabled && dependencies.Interfaces.McpAgentService)
		{
			services.AddSingleton<IMcpAgentService>(provider => new McpAgentService(provider.GetRequiredService<IConfiguration>()));
		}

		if (dependencies.Interfaces.LoadBalancing)
		{
			services.AddScoped<ILoadBalancingService, LoadBalancingService>();
		}

		if (dependencies.Interfaces.AiDecisionService)
		{
			if (productionMode)
			{
				services.AddHttpClient<IAiDecisionService, XAiDecisionService>();
			}
			else
			{
				services.AddSingleton<IAiDecisionService, FakeAiDecisionService>();
			}
		}
	}
}
