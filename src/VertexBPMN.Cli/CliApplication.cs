using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using VertexBPMN.Application;
using VertexBPMN.Application.Configuration;
using VertexBPMN.Application.Import;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Engine.Configuration;
using VertexBPMN.Engine.Parsing;

namespace VertexBPMN.Cli;
internal sealed class CliApplication
{
	private readonly TextWriter _output;
	private readonly TextWriter _error;
	private readonly IProcessEngine _engine;
	private readonly IBpmnParser _bpmnParser;
	private readonly ICmmnParser _cmmnParser;
	private readonly IWorkerNodeManager _workerManager;
	private readonly IDependencyRegistry _dependencyRegistry;
	private readonly IWorkflowTriggerService _triggerService;
	private readonly IRepositoryService _repositoryService;
	private readonly IRuntimeService _runtimeService;
	private readonly ICredentialService _credentialService;
	private readonly IConnectorService _connectorService;
	private readonly IConnectorTemplateService _connectorTemplateService;
	private readonly IFormDefinitionService _formDefinitionService;
	private readonly IDecisionService _decisionService;
	private readonly ISemanticValidationService _validationService;
	private readonly IN8nWorkflowImporter _n8nImporter;
	private readonly IOpenApiConnectorTemplateImporter _openApiImporter;
	private readonly IPollingTriggerService _pollingTriggerService;
	private readonly DashboardLauncher _dashboardLauncher;
	private readonly IRecordedOutputReplayService _recordedOutputReplayService;
	public CliApplication(IServiceProvider services, TextWriter output, TextWriter error)
	{
		_output = output;
		_error = error;
		_engine = services.GetRequiredService<IProcessEngine>();
		_bpmnParser = services.GetRequiredService<IBpmnParser>();
		_cmmnParser = services.GetRequiredService<ICmmnParser>();
		_workerManager = services.GetRequiredService<IWorkerNodeManager>();
		_dependencyRegistry = services.GetRequiredService<IDependencyRegistry>();
		_triggerService = services.GetRequiredService<IWorkflowTriggerService>();
		_repositoryService = services.GetRequiredService<IRepositoryService>();
		_runtimeService = services.GetRequiredService<IRuntimeService>();
		_credentialService = services.GetRequiredService<ICredentialService>();
		_connectorService = services.GetRequiredService<IConnectorService>();
		_connectorTemplateService = services.GetRequiredService<IConnectorTemplateService>();
		_formDefinitionService = services.GetRequiredService<IFormDefinitionService>();
		_decisionService = services.GetRequiredService<IDecisionService>();
		_validationService = services.GetRequiredService<ISemanticValidationService>();
		_n8nImporter = services.GetRequiredService<IN8nWorkflowImporter>();
		_openApiImporter = services.GetRequiredService<IOpenApiConnectorTemplateImporter>();
		_pollingTriggerService = services.GetRequiredService<IPollingTriggerService>();
		_dashboardLauncher = services.GetRequiredService<DashboardLauncher>();
		_recordedOutputReplayService = services.GetRequiredService<IRecordedOutputReplayService>();
	}

	public async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
	{
		if (args.Length == 0)
		{
			return await RunInteractiveAsync(cancellationToken);
		}

		if (args is ["--help"] or ["-h"])
		{
			WriteHelp(_output);
			return 0;
		}

		return await ExecuteCommandAsync(args, cancellationToken);
	}

	private async Task<int> RunInteractiveAsync(CancellationToken cancellationToken)
	{
		await _output.WriteLineAsync($"VertexBPMN CLI - {GetEngineType()} engine", cancellationToken);
		while (!cancellationToken.IsCancellationRequested)
		{
			await _output.WriteAsync("vertexbpmn> ", cancellationToken);
			var line = await Console.In.ReadLineAsync(cancellationToken);
			if (line is null)
			{
				break;
			}

			var command = Tokenize(line);
			if (command.Count == 0)
			{
				continue;
			}

			if (command[0] is "exit" or "quit")
			{
				break;
			}

			if (command[0] is "help" or "--help")
			{
				WriteHelp(_output);
				continue;
			}

			if (command[0] == "clear")
			{
				Console.Clear();
				continue;
			}

			await ExecuteCommandAsync(command.ToArray(), cancellationToken);
		}

		return 0;
	}

	private async Task<int> ExecuteCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		try
		{
			return await DispatchCommandAsync(args, cancellationToken);
		}
		catch (OperationCanceledException)when (cancellationToken.IsCancellationRequested)
		{
			// Diagnostics must still be written after the command token has been cancelled.
			await _error.WriteLineAsync("Operation cancelled.", CancellationToken.None);
			return 130;
		}
		catch (CliUsageException exception)
		{
			await _error.WriteLineAsync($"Usage error: {exception.Message}", CancellationToken.None);
			return 2;
		}
		catch (Exception exception)
		{
			await _error.WriteLineAsync($"Error: {exception.Message}", CancellationToken.None);
			return 1;
		}
	}

	private async Task PrintStatusAsync(CancellationToken cancellationToken)
	{
		if (_engine is not IDistributedProcessEngine distributedEngine)
		{
			await _output.WriteLineAsync($"Engine: {GetEngineType()}", cancellationToken);
			await _output.WriteLineAsync("Workers: unavailable, pending tokens: unavailable, pending case tokens: unavailable", cancellationToken);
			return;
		}

		var workers = await _workerManager.GetActiveWorkersAsync();
		var pending = await distributedEngine.GetPendingTokensAsync(cancellationToken);
		var cases = await distributedEngine.GetPendingCaseTokensAsync(cancellationToken);
		await _output.WriteLineAsync($"Engine: {GetEngineType()}", cancellationToken);
		await _output.WriteLineAsync($"Workers: {workers.Count}, pending tokens: {pending.Count}, pending case tokens: {cases.Count}", cancellationToken);
	}

	private async Task PrintPendingAsync(CancellationToken cancellationToken)
	{
		RequireDistributedEngine();
		var distributedEngine = (IDistributedProcessEngine)_engine;
		var tokens = await distributedEngine.GetPendingTokensAsync(cancellationToken);
		var caseTokens = await distributedEngine.GetPendingCaseTokensAsync(cancellationToken);
		await _output.WriteLineAsync($"Execution tokens: {tokens.Count}", cancellationToken);
		foreach (var token in tokens)
		{
			await _output.WriteLineAsync($"  {token.Id} -> {token.CurrentNodeId} ({token.State})", cancellationToken);
		}

		await _output.WriteLineAsync($"Case tokens: {caseTokens.Count}", cancellationToken);
		foreach (var token in caseTokens)
		{
			await _output.WriteLineAsync($"  {token.Id} -> {token.CurrentPlanItemId}", cancellationToken);
		}
	}

	private async Task PrintWorkersAsync()
	{
		var workers = await _workerManager.GetActiveWorkersAsync();
		if (workers.Count == 0)
		{
			await _output.WriteLineAsync("No active workers.");
			return;
		}

		foreach (var worker in workers)
		{
			await _output.WriteLineAsync($"{worker.Id}: {worker.CurrentLoad}/{worker.MaxCapacity} on {worker.HostName}");
		}
	}

	private string GetEngineType() => _engine is IDistributedProcessEngine ? nameof(ProcessEngineType.Distributed) : nameof(ProcessEngineType.Simple);
	private void RequireDistributedEngine()
	{
		if (_engine is not IDistributedProcessEngine)
		{
			throw new CliUsageException("This command requires ProcessEngine:Type=Distributed.");
		}
	}

	private async Task ExecuteTriggerCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		RequireArguments(args, 2);
		switch (args[1].ToLowerInvariant())
		{
			case "create":
				RequireArguments(args, 4);
				var created = await _triggerService.CreateAsync(args[2], args[3], args.Length > 4 ? args[4] : null, cancellationToken);
				await _output.WriteLineAsync($"Trigger registered: {created.Trigger.Id}", cancellationToken);
				await _output.WriteLineAsync($"Invoke path: {created.InvokePath}", cancellationToken);
				await _output.WriteLineAsync($"Secret (store securely; shown once): {created.Secret}", cancellationToken);
				break;
			case "list":
				foreach (var trigger in await _triggerService.ListAsync(args.Length > 2 ? args[2] : null, cancellationToken))
				{
					await _output.WriteLineAsync($"{trigger.Id}  {trigger.Name}  {trigger.ProcessDefinitionKey}  {(trigger.Enabled ? "enabled" : "disabled")}  invocations={trigger.InvocationCount}", cancellationToken);
				}

				break;
			case "invoke":
				RequireArguments(args, 4);
				var triggerId = ParseGuid(args[2]);
				Dictionary<string, object?>? variables = null;
				if (args.Length > 4)
				{
					variables = JsonSerializer.Deserialize<Dictionary<string, object?>>(args[4]) ?? throw new CliUsageException("Variables must be a JSON object.");
				}

				var result = await _triggerService.InvokeAsync(triggerId, args[3], variables, args.Length > 5 ? args[5] : null, cancellationToken);
				if (result.Status != WorkflowTriggerInvocationStatus.Started)
				{
					throw new CliUsageException($"Trigger invocation failed: {result.Status}.");
				}

				await _output.WriteLineAsync($"Process started: {result.ProcessInstance!.Id}", cancellationToken);
				break;
			case "enable":
			case "disable":
				RequireArguments(args, 3);
				if (!await _triggerService.UpdateAsync(ParseGuid(args[2]), null, args[1].Equals("enable", StringComparison.OrdinalIgnoreCase), args.Length > 3 ? args[3] : null, cancellationToken))
				{
					throw new CliUsageException("Trigger not found.");
				}

				await _output.WriteLineAsync($"Trigger {args[1].ToLowerInvariant()}d: {args[2]}", cancellationToken);
				break;
			case "delete":
				RequireArguments(args, 3);
				if (!await _triggerService.DeleteAsync(ParseGuid(args[2]), args.Length > 3 ? args[3] : null, cancellationToken))
				{
					throw new CliUsageException("Trigger not found.");
				}

				await _output.WriteLineAsync($"Trigger deleted: {args[2]}", cancellationToken);
				break;
			default:
				throw new CliUsageException("Usage: trigger create <name> <process-key> [tenant] | list [tenant] | invoke <id> <secret> [variables-json] [business-key] | enable|disable <id> [tenant] | delete <id> [tenant]");
		}
	}

	private async Task ExecutePollingTriggerCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		RequireArguments(args, 2);
		switch (args[1].ToLowerInvariant())
		{
			case "create":
				RequireArguments(args, 6);
				var attributesJson = args.Length > 5 ? args[5] : "{}";
				var attributes = JsonSerializer.Deserialize<Dictionary<string, string>>(attributesJson) ?? throw new CliUsageException("ConnectorAttributes must be a JSON object.");
				var interval = args.Length > 6 && int.TryParse(args[6], out var parsedInterval) ? parsedInterval : 60;
				var createdTrigger = await _pollingTriggerService.CreateAsync(new PollingTriggerWriteRequest(args[2], args[3], args[4], JsonSerializer.Serialize(attributes), null, interval), TenantAt(args, 7), cancellationToken);
				await _output.WriteLineAsync($"Polling trigger created: {createdTrigger.Trigger.Id}", cancellationToken);
				break;
			case "list":
				foreach (var trigger in await _pollingTriggerService.ListAsync(TenantAt(args, 2), cancellationToken))
				{
					await _output.WriteLineAsync($"{trigger.Id}  {trigger.Name}  {trigger.ProcessDefinitionKey}  {trigger.ConnectorType}  {(trigger.Enabled ? "enabled" : "disabled")}  failures={trigger.ConsecutiveFailures}", cancellationToken);
				}

				break;
			case "enable":
			case "disable":
				RequireArguments(args, 3);
				if (!await _pollingTriggerService.UpdateAsync(ParseGuid(args[2]), null, args[1].Equals("enable", StringComparison.OrdinalIgnoreCase), TenantAt(args, 3), cancellationToken))
				{
					throw new CliUsageException("Polling trigger not found.");
				}

				await _output.WriteLineAsync($"Polling trigger {args[1].ToLowerInvariant()}d: {args[2]}", cancellationToken);
				break;
			case "delete":
				RequireArguments(args, 3);
				if (!await _pollingTriggerService.DeleteAsync(ParseGuid(args[2]), TenantAt(args, 3), cancellationToken))
				{
					throw new CliUsageException("Polling trigger not found.");
				}

				await _output.WriteLineAsync($"Polling trigger deleted: {args[2]}", cancellationToken);
				break;
			case "poll-now":
				RequireArguments(args, 3);
				var polledTrigger = await _pollingTriggerService.PollNowAsync(ParseGuid(args[2]), TenantAt(args, 3), cancellationToken) ?? throw new CliUsageException("Polling trigger not found.");
				await _output.WriteLineAsync($"Polled: NextDueAt={polledTrigger.NextDueAt} failures={polledTrigger.ConsecutiveFailures}", cancellationToken);
				break;
			default:
				throw new CliUsageException("Usage: polling-trigger create <name> <process-key> <connector-type> [attributes-json] [interval] [tenant] | list [tenant] | enable|disable <id> [tenant] | delete <id> [tenant] | poll-now <id> [tenant]");
		}
	}

	private async Task ExecuteCredentialCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		RequireArguments(args, 2);
		switch (args[1].ToLowerInvariant())
		{
			case "create":
				RequireArguments(args, 5);
				var secrets = JsonSerializer.Deserialize<Dictionary<string, string>>(args[4]) ?? throw new CliUsageException("Secrets must be a JSON object.");
				var credential = await _credentialService.CreateAsync(TenantAt(args, 6), new(args[2], args[3], args.Length > 5 ? args[5] : null, secrets), cancellationToken);
				await _output.WriteLineAsync($"Credential created: {credential.Id}", cancellationToken);
				break;
			case "list":
				foreach (var item in await _credentialService.ListAsync(TenantAt(args, 2), cancellationToken))
				{
					await _output.WriteLineAsync($"{item.Id}  {item.Name}  {item.Type}", cancellationToken);
				}

				break;
			case "rotate":
				RequireArguments(args, 5);
				if (!await _credentialService.RotateSecretAsync(TenantAt(args, 5), args[2], new(args[3], args[4]), cancellationToken))
				{
					throw new CliUsageException("Credential not found.");
				}

				await _output.WriteLineAsync($"Credential secret rotated: {args[2]}", cancellationToken);
				break;
			default:
				throw new CliUsageException("Usage: credential create <name> <type> <secrets-json> [description] [tenant] | list [tenant] | rotate <id> <key> <value> [tenant]");
		}
	}

	private async Task ExecuteConnectorCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		RequireArguments(args, 2);
		switch (args[1].ToLowerInvariant())
		{
			case "list":
				foreach (var item in await _connectorService.ListAsync(TenantAt(args, 2), cancellationToken))
				{
					await _output.WriteLineAsync($"{item.Id}  {item.Name}  {item.Type}  {(item.Enabled ? "enabled" : "disabled")}", cancellationToken);
				}

				break;
			case "create":
				RequireArguments(args, 4);
				var connector = await _connectorService.CreateAsync(TenantAt(args, 7), new(args[2], args[3], null, args.Length > 4 ? args[4] : null, args.Length > 5 ? args[5] : null, args.Length > 6 ? args[6] : null), cancellationToken);
				await _output.WriteLineAsync($"Connector created: {connector.Id}", cancellationToken);
				break;
			case "test":
				RequireArguments(args, 3);
				var result = await _connectorService.TestAsync(TenantAt(args, 3), args[2], cancellationToken) ?? throw new CliUsageException("Connector not found.");
				await _output.WriteLineAsync($"Connector test: {(result.Success ? "success" : "failed")} - {result.Message}", cancellationToken);
				break;
			case "import-openapi":
				RequireArguments(args, 3);
				var importTenant = TenantAt(args, 3);
				var openApiResult = _openApiImporter.Import(await ReadFileAsync(args[2]), importTenant);
				foreach (var template in openApiResult.Templates)
				{
					await _connectorTemplateService.CreateAsync(importTenant, template, cancellationToken);
				}

				foreach (var item in openApiResult.Report)
				{
					await _output.WriteLineAsync($"{item.Disposition}: {item.OperationId} - {item.Message}", cancellationToken);
				}

				break;
			default:
				throw new CliUsageException("Usage: connector list [tenant] | create <name> <type> [endpoint] [credential-id] [template-id] [tenant] | test <id> [tenant] | import-openapi <spec.json> [tenant]");
		}
	}

	private async Task ExecuteTemplateCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		if (args.Length is> 1 && !args[1].Equals("list", StringComparison.OrdinalIgnoreCase))
		{
			throw new CliUsageException("Usage: template list [tenant]");
		}

		foreach (var template in await _connectorTemplateService.ListAsync(TenantAt(args, 2), cancellationToken))
		{
			await _output.WriteLineAsync($"{template.Id}  {template.Name}  {template.Category}", cancellationToken);
		}
	}

	private async Task<bool> PrintValidationAsync(string bpmnXml)
	{
		var validation = await _validationService.ValidateBpmnAsync(bpmnXml);
		await _output.WriteLineAsync(validation.IsValid ? "BPMN is valid." : "BPMN is invalid.");
		foreach (var error in validation.Errors ?? [])
		{
			await _output.WriteLineAsync($"Error: {error}");
		}

		foreach (var warning in validation.Warnings ?? [])
		{
			await _output.WriteLineAsync($"Warning: {warning}");
		}
		return validation.IsValid;
	}

	private static Guid ParseGuid(string value) => Guid.TryParse(value, out var id) ? id : throw new CliUsageException($"Invalid trigger id: {value}");
	private static string TenantAt(string[] args, int index) => args.Length > index && !string.IsNullOrWhiteSpace(args[index]) ? args[index] : "default";
	private async Task ExecuteConfigCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		if (args.Length == 1 || args[1].Equals("list", StringComparison.OrdinalIgnoreCase))
		{
			foreach (var entry in await _dependencyRegistry.ListAsync(cancellationToken))
			{
				await _output.WriteLineAsync($"{entry.Key}={entry.Value}", cancellationToken);
			}

			return;
		}

		switch (args[1].ToLowerInvariant())
		{
			case "get":
				RequireArguments(args, 3);
				var entry = await _dependencyRegistry.GetAsync(args[2], cancellationToken);
				if (entry is null)
				{
					throw new CliUsageException($"Configuration key not found: {args[2]}");
				}

				await _output.WriteLineAsync(entry.Value, cancellationToken);
				break;
			case "set":
				RequireArguments(args, 4);
				await _dependencyRegistry.SetAsync(args[2], args[3], cancellationToken);
				await _output.WriteLineAsync($"Configuration saved: {args[2]}", cancellationToken);
				break;
			case "remove":
			case "delete":
				RequireArguments(args, 3);
				if (!await _dependencyRegistry.RemoveAsync(args[2], cancellationToken))
				{
					throw new CliUsageException($"Configuration key not found: {args[2]}");
				}

				await _output.WriteLineAsync($"Configuration removed: {args[2]}", cancellationToken);
				break;
			default:
				throw new CliUsageException("Usage: config list | get <key> | set <key> <value> | remove <key>");
		}
	}

	private async Task PrintTraceAsync(Task<List<string>> traceTask)
	{
		foreach (var line in await traceTask)
		{
			await _output.WriteLineAsync(line);
		}
	}

	private static async Task<string> ReadFileAsync(string path)
	{
		if (!File.Exists(path))
		{
			throw new CliUsageException($"File not found: {path}");
		}

		return await File.ReadAllTextAsync(path);
	}

	private static void RequireArguments(string[] args, int count)
	{
		if (args.Length < count)
		{
			throw new CliUsageException("Missing arguments. Use 'help' for command syntax.");
		}
	}

	internal static bool IsHelpRequest(string[] args) => args is ["--help"] or ["-h"] or ["help"];
	internal static void WriteHelp(TextWriter output)
	{
		output.WriteLine("VertexBPMN CLI");
		output.WriteLine("  execute <bpmn-file>                         Execute a BPMN file");
		output.WriteLine("  execute-id <process-id>                     Execute a registered BPMN process");
		output.WriteLine("  deploy-bpmn <bpmn-file> [tenant]            Persist BPMN for later execution or triggers");
		output.WriteLine("  deploy-dmn <dmn-file> [tenant]              Deploy a DMN decision table");
		output.WriteLine("  deploy-form <form-json> [tenant]            Deploy a form schema");
		output.WriteLine("  test-run <bpmn-file> <variables-json> [tenant] Deploy and start a test process");
		output.WriteLine("  validate <bpmn-file>                         Validate BPMN semantics");
		output.WriteLine("  import-n8n <workflow-json> [output-bpmn] [tenant] Convert an n8n workflow and print its import report");
		output.WriteLine("  register-bpmn <id> <bpmn-file>              Register BPMN");
		output.WriteLine("  register-cmmn <id> <cmmn-file>              Register CMMN");
		output.WriteLine("  register-dmn <id> <dmn-file>                Register DMN");
		output.WriteLine("  execute-case <cmmn-file>                    Execute a CMMN case");
		output.WriteLine("  status | pending | workers                  Inspect local runtime");
		output.WriteLine("  dashboard | studio                          Start API, Studio and browser");
		output.WriteLine("  config list                                List persisted configuration");
		output.WriteLine("  config get <key>                           Read persisted configuration");
		output.WriteLine("  config set <key> <value>                   Persist configuration value");
		output.WriteLine("  config remove <key>                        Remove persisted configuration");
		output.WriteLine("  trigger create <name> <process-key> [tenant]");
		output.WriteLine("  trigger list [tenant]                      List registered workflow triggers");
		output.WriteLine("  trigger invoke <id> <secret> [json] [key]  Start a workflow through a trigger");
		output.WriteLine("  trigger enable|disable <id> [tenant]");
		output.WriteLine("  trigger delete <id> [tenant]");
		output.WriteLine("  credential create|list|rotate ...           Manage credential metadata and secrets");
		output.WriteLine("  connector create|list|test ...              Manage and test connectors");
		output.WriteLine("  template list [tenant]                      List connector templates");
		output.WriteLine("  clear | help | exit                         REPL commands");
	}

	private static List<string> Tokenize(string input)
	{
		var tokens = new List<string>();
		var current = new StringBuilder();
		var quote = '\0';
		foreach (var character in input.Trim())
		{
			if (quote != '\0')
			{
				if (character == quote)
				{
					quote = '\0';
				}
				else
				{
					current.Append(character);
				}
			}
			else if (character is '\'' or '"')
			{
				quote = character;
			}
			else if (char.IsWhiteSpace(character))
			{
				if (current.Length > 0)
				{
					tokens.Add(current.ToString());
					current.Clear();
				}
			}
			else
			{
				current.Append(character);
			}
		}

		if (current.Length > 0)
		{
			tokens.Add(current.ToString());
		}

		return tokens;
	}

	[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "S3871", Justification = "CLI usage errors are caught inside ExecuteCommandAsync and converted to exit code 2; the exception never forms a public library contract.")]
	private sealed class CliUsageException(string message) : Exception(message);
	private Task<int> DispatchCommandAsync(string[] args, CancellationToken cancellationToken) => args[0].ToLowerInvariant() switch
	{
		"status" => RunStatusCommandAsync(cancellationToken),
		"pending" => RunPendingCommandAsync(cancellationToken),
		"workers" => RunWorkersCommandAsync(),
		"dashboard" or "studio" => RunDashboardCommandAsync(cancellationToken),
		"config" => RunConfigCommandAsync(args, cancellationToken),
		"trigger" => RunTriggerCommandAsync(args, cancellationToken),
		"credential" => RunCredentialCommandAsync(args, cancellationToken),
		"connector" => RunConnectorCommandAsync(args, cancellationToken),
		"polling-trigger" => RunPollingTriggerCommandAsync(args, cancellationToken),
		"template" => RunTemplateCommandAsync(args, cancellationToken),
		"validate" => RunValidateCommandAsync(args),
		"import-n8n" => RunImportN8nCommandAsync(args, cancellationToken),
		"execute" => RunExecuteCommandAsync(args, cancellationToken),
		"execute-id" => RunExecuteIdCommandAsync(args, cancellationToken),
		"deploy-bpmn" => RunDeployBpmnCommandAsync(args, cancellationToken),
		"deploy-dmn" => RunDeployDmnCommandAsync(args),
		"deploy-form" => RunDeployFormCommandAsync(args, cancellationToken),
		"test-run" => RunTestRunCommandAsync(args, cancellationToken),
		"register-bpmn" => RunRegisterBpmnCommandAsync(args, cancellationToken),
		"register-cmmn" => RunRegisterCmmnCommandAsync(args),
		"register-dmn" => RunRegisterDmnCommandAsync(args),
		"execute-case" => RunExecuteCaseCommandAsync(args, cancellationToken),
		"help" or "--help" => RunHelpCommandAsync(),
		_ => throw new CliUsageException($"Unknown command '{args[0]}'. Use 'help' for available commands.")};
	private async Task<int> RunStatusCommandAsync(CancellationToken cancellationToken)
	{
		await PrintStatusAsync(cancellationToken);
		return 0;
	}

	private async Task<int> RunPendingCommandAsync(CancellationToken cancellationToken)
	{
		await PrintPendingAsync(cancellationToken);
		return 0;
	}

	private async Task<int> RunWorkersCommandAsync()
	{
		RequireDistributedEngine();
		await PrintWorkersAsync();
		return 0;
	}

	private async Task<int> RunDashboardCommandAsync(CancellationToken cancellationToken)
	{
		await _dashboardLauncher.OpenAsync(cancellationToken);
		return 0;
	}

	private async Task<int> RunConfigCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		await ExecuteConfigCommandAsync(args, cancellationToken);
		return 0;
	}

	private async Task<int> RunTriggerCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		await ExecuteTriggerCommandAsync(args, cancellationToken);
		return 0;
	}

	private async Task<int> RunCredentialCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		await ExecuteCredentialCommandAsync(args, cancellationToken);
		return 0;
	}

	private async Task<int> RunConnectorCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		await ExecuteConnectorCommandAsync(args, cancellationToken);
		return 0;
	}

	private async Task<int> RunPollingTriggerCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		await ExecutePollingTriggerCommandAsync(args, cancellationToken);
		return 0;
	}

	private async Task<int> RunTemplateCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		await ExecuteTemplateCommandAsync(args, cancellationToken);
		return 0;
	}

	private async Task<int> RunValidateCommandAsync(string[] args)
	{
		RequireArguments(args, 2);
		return await PrintValidationAsync(await ReadFileAsync(args[1])) ? 0 : 1;
	}

	private async Task<int> RunImportN8nCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		RequireArguments(args, 2);
		var importTenant = args.Length > 3 ? args[3] : "default";
		var imported = await _n8nImporter.ImportAsync(await ReadFileAsync(args[1]), await _credentialService.ListAsync(importTenant, cancellationToken), importTenant, _repositoryService, cancellationToken);
		var outputPath = args.Length > 2 ? args[2] : Path.ChangeExtension(args[1], ".bpmn");
		await File.WriteAllTextAsync(outputPath, imported.BpmnXml, cancellationToken);
		await _output.WriteLineAsync($"n8n workflow imported: {outputPath}", cancellationToken);
		foreach (var item in imported.Report)
		{
			await _output.WriteLineAsync($"{item.Disposition}: {item.NodeName} - {item.Message}", cancellationToken);
			if (item.Code is not null)
			{
				await _output.WriteLineAsync($"  Code: {item.Code}", cancellationToken);
			}
		}

		return 0;
	}

	private async Task<int> RunExecuteCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		RequireArguments(args, 2);
		var model = await _bpmnParser.ParseAsync(await ReadFileAsync(args[1]), cancellationToken);
		await PrintTraceAsync(_engine.ExecuteAsync(model, cancellationToken));
		return 0;
	}

	private async Task<int> RunExecuteIdCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		RequireArguments(args, 2);
		await PrintTraceAsync(_engine.ExecuteProcessAsync(args[1], cancellationToken));
		return 0;
	}

	private async Task<int> RunDeployBpmnCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		RequireArguments(args, 2);
		var deployed = await _repositoryService.DeployAsync(await ReadFileAsync(args[1]), Path.GetFileName(args[1]), args.Length > 2 ? args[2] : null, cancellationToken);
		await _output.WriteLineAsync($"BPMN deployed: {deployed.Key} ({deployed.Id})", cancellationToken);
		return 0;
	}

	private async Task<int> RunDeployDmnCommandAsync(string[] args)
	{
		RequireArguments(args, 2);
		var dmnPath = args[1];
		var decisionKey = Path.GetFileNameWithoutExtension(dmnPath);
		await _decisionService.DeployAsync(decisionKey, decisionKey, await ReadFileAsync(dmnPath), args.Length > 2 ? args[2] : null);
		await _output.WriteLineAsync($"DMN deployed: {decisionKey}");
		return 0;
	}

	private async Task<int> RunDeployFormCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		RequireArguments(args, 2);
		var formPath = args[1];
		var formKey = Path.GetFileNameWithoutExtension(formPath);
		var form = await _formDefinitionService.CreateAsync(TenantAt(args, 2), new(formKey, formKey, await ReadFileAsync(formPath)), cancellationToken);
		await _output.WriteLineAsync($"Form deployed: {form.Key} ({form.Id})", cancellationToken);
		return 0;
	}

	private async Task<int> RunTestRunCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		var useRecordedOutputs = args.Any(a => a == "--use-recorded-outputs");
		var cmdArgs = args.Where(a => a != "--use-recorded-outputs").ToArray();
		RequireArguments(cmdArgs, 3);
		var tenant = args.Length > 3 ? args[3] : null;
		var testPath = cmdArgs[1];
		var testDefinition = await _repositoryService.DeployAsync(await ReadFileAsync(testPath), Path.GetFileName(testPath), tenant, cancellationToken);
		var variables = JsonSerializer.Deserialize<Dictionary<string, object>>(await ReadFileAsync(cmdArgs[2])) ?? throw new CliUsageException("Variables must be a JSON object.");
		if (useRecordedOutputs)
		{
			var parsedModel = await _bpmnParser.ParseAsync(await ReadFileAsync(testPath), cancellationToken);
			var replayModel = await _recordedOutputReplayService.RewriteForReplayAsync(tenant ?? "default", testDefinition.Key, parsedModel, cancellationToken);
			var trace = await _engine.ExecuteAsync(replayModel, cancellationToken);
			await _output.WriteLineAsync($"Test run (recorded-output replay) {testDefinition.Key}:", cancellationToken);
			foreach (var line in trace)
			{
				await _output.WriteLineAsync("  " + line, cancellationToken);
			}
		}
		else
		{
			var instance = await _runtimeService.StartProcessByKeyAsync(testDefinition.Key, variables, $"cli-test-{Guid.NewGuid():N}", tenant, null, cancellationToken);
			await _output.WriteLineAsync($"Test run started: {instance.Id} ({testDefinition.Key})", cancellationToken);
		}

		return 0;
	}

	private async Task<int> RunRegisterBpmnCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		RequireArguments(args, 3);
		await _engine.RegisterBpmnModelAsync(args[1], await ReadFileAsync(args[2]), cancellationToken);
		await _output.WriteLineAsync($"BPMN registered: {args[1]}", cancellationToken);
		return 0;
	}

	private async Task<int> RunRegisterCmmnCommandAsync(string[] args)
	{
		RequireArguments(args, 3);
		await _engine.RegisterCmmnModelAsync(args[1], await ReadFileAsync(args[2]));
		await _output.WriteLineAsync($"CMMN registered: {args[1]}");
		return 0;
	}

	private async Task<int> RunRegisterDmnCommandAsync(string[] args)
	{
		RequireArguments(args, 3);
		await _engine.RegisterDmnModelAsync(args[1], await ReadFileAsync(args[2]));
		await _output.WriteLineAsync($"DMN registered: {args[1]}");
		return 0;
	}

	private async Task<int> RunExecuteCaseCommandAsync(string[] args, CancellationToken cancellationToken)
	{
		RequireArguments(args, 2);
		var caseModel = await _cmmnParser.ParseAsync(await ReadFileAsync(args[1]), cancellationToken);
		await PrintTraceAsync(_engine.ExecuteCaseAsync(caseModel, cancellationToken));
		return 0;
	}

	private Task<int> RunHelpCommandAsync()
	{
		WriteHelp(_output);
		return Task.FromResult(0);
	}
}
