using System.Collections.Concurrent;
using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Playwright;
using Npgsql;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

/// <summary>
/// Starts the real API and Studio for explicitly enabled local browser tests.
/// PostgreSQL and RabbitMQ remain externally managed so the host works with
/// WSLC as well as native local installations.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public xUnit test fixture referenced via IClassFixture<T>.")]
public sealed partial class LocalStudioE2ETestHost : IAsyncLifetime
{
	public const string EnabledEnvironmentVariable = "VERTEXBPMN_STUDIO_E2E_ENABLED";

	private readonly ConcurrentQueue<string> _apiLogs = new();
	private readonly ConcurrentQueue<string> _studioLogs = new();
	private readonly ConcurrentDictionary<IPage, BrowserArtifactSession> _browserArtifactSessions = new();
	private readonly ConcurrentStack<ApiCleanupRequest> _cleanupRequests = new();
	private readonly ConcurrentStack<ProcessDefinitionCleanup> _processDefinitionCleanups = new();
	private readonly List<IsolatedDatabase> _isolatedDatabases = [];
	private Process? _apiProcess;
	private Process? _studioProcess;
	private IPlaywright? _playwright;
	private string? _workingDirectory;
	private readonly string _fixtureSigningKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
	private string TokenIssuer => $"urn:vertexbpmn:studio-e2e:{RunId}";
	private string StudioTokenFile => Path.Combine(_workingDirectory!, "studio-access-token");
	private StudioUseCaseTraceability? _traceability;

	public static bool IsEnabled =>
		string.Equals(
			Environment.GetEnvironmentVariable(EnabledEnvironmentVariable),
			"true",
			StringComparison.OrdinalIgnoreCase);

	public string RunId { get; private set; } = string.Empty;
	public string TenantId => CapacityEnabled ? "tenant-a" : $"studio-e2e-{RunId}";
	public string AgentTenantName => $"Agent E2E {RunId}";
	public Uri ApiBaseAddress { get; private set; } = null!;
	public Uri StudioBaseAddress { get; private set; } = null!;
	public IBrowser Browser { get; private set; } = null!;
	public IReadOnlyList<string> ApiLogs => _apiLogs.ToArray();
	public IReadOnlyList<string> StudioLogs => _studioLogs.ToArray();

	/// <summary>
	/// Gets the PostgreSQL databases created exclusively for the current test run.
	/// </summary>
	public IReadOnlyList<string> IsolatedDatabaseNames => _isolatedDatabases.Select(database => database.Name).ToArray();

	/// <summary>
	/// Creates an isolated browser page with tracing and diagnostic collection enabled.
	/// </summary>
	public async Task<IPage> CreatePageAsync([CallerMemberName] string scenarioName = "")
	{
		if (!_modelingStudioRunning)
		{
			await WriteStudioAccessTokenAsync();
		}
		var context = await Browser.NewContextAsync();
		await context.Tracing.StartAsync(new()
		{
			Screenshots = true,
			Snapshots = true,
			Sources = true
		});

		var page = await context.NewPageAsync();
		// Theories otherwise share CallerMemberName and overwrite one another's traces.
		var session = new BrowserArtifactSession(scenarioName, context, Guid.NewGuid().ToString("N"));
		page.PageError += (_, error) => session.BrowserConsole.Enqueue($"page-error: {error}");
		page.Console += (_, message) => session.BrowserConsole.Enqueue($"{message.Type}: {message.Text}");
		page.RequestFailed += (_, request) => session.FailedRequests.Enqueue(
			$"{request.Method} {request.Url}: {request.Failure}");
		_browserArtifactSessions[page] = session;
		return page;
	}

	/// <summary>
	/// Saves browser and server diagnostics before closing an isolated test page.
	/// </summary>
	public async Task ClosePageAsync(IPage page)
	{
		if (!_browserArtifactSessions.TryRemove(page, out var session))
		{
			await page.CloseAsync();
			return;
		}

		var artifactDirectory = GetScenarioArtifactDirectory($"{session.ScenarioName}--{session.SessionId}");
		Directory.CreateDirectory(artifactDirectory);
		var diagnosticErrors = new List<string>();

		if (_traceability is not null)
		{
			await File.WriteAllTextAsync(Path.Combine(artifactDirectory, "scenario.json"),
				_traceability.Describe(RunId, session.ScenarioName, session.SessionId, TestContext.Current.Test?.TestDisplayName));
		}

		try
		{
			await page.ScreenshotAsync(new()
			{
				Path = Path.Combine(artifactDirectory, "final-page.png"),
				FullPage = true
			});
		}
		catch (PlaywrightException exception)
		{
			diagnosticErrors.Add($"Screenshot: {exception.Message}");
		}

		try
		{
			await session.Context.Tracing.StopAsync(new()
			{
				Path = Path.Combine(artifactDirectory, "playwright-trace.zip")
			});
		}
		catch (PlaywrightException exception)
		{
			diagnosticErrors.Add($"Trace: {exception.Message}");
		}

		await File.WriteAllLinesAsync(
			Path.Combine(artifactDirectory, "browser-console.log"),
			session.BrowserConsole);
		await File.WriteAllLinesAsync(
			Path.Combine(artifactDirectory, "failed-requests.log"),
			session.FailedRequests);
		await File.WriteAllLinesAsync(Path.Combine(artifactDirectory, "api.log"), ApiLogs);
		await File.WriteAllLinesAsync(Path.Combine(artifactDirectory, "studio.log"), StudioLogs);
		if (diagnosticErrors.Count > 0)
		{
			await File.WriteAllLinesAsync(Path.Combine(artifactDirectory, "artifact-errors.log"), diagnosticErrors);
		}

		await session.Context.CloseAsync();
	}

	/// <summary>
	/// Registers an API request that is executed during fixture teardown in reverse order.
	/// </summary>
	public void RegisterApiCleanup(HttpMethod method, string relativeUri, string? tenantId = null) =>
		_cleanupRequests.Push(new(method, relativeUri, tenantId));

	public void RegisterApiCleanup(HttpMethod method, Uri relativeUri, string? tenantId = null) =>
		RegisterApiCleanup(method, relativeUri.ToString(), tenantId);

	/// <summary>
	/// Registers all versions of a process key for fixture teardown.
	/// </summary>
	public void RegisterProcessDefinitionCleanup(string processKey, string? tenantId = null) =>
		_processDefinitionCleanups.Push(new(processKey, tenantId));

    private Process? _endpointApiProcess;

    public async Task<HttpClient> CreateEndpointRuntimeClientAsync(string tenantId)
    {
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string Connection(string key)
        {
            var settings = new NpgsqlConnectionStringBuilder(RequiredEnvironment($"VERTEXBPMN_E2E_{key}_CONNECTION"));
            settings.Database = IsolatedDatabaseNames.Single(name => name.StartsWith(settings.Database + "_e2e_", StringComparison.Ordinal));
            return settings.ConnectionString;
        }
        var environment = BuildApiEnvironment(Connection("BPMN"), Connection("TENANT"), Connection("SIMULATION"), Connection("EVENTS"), Connection("DECISION"));
        environment["Jwt__SecretKey"] = secret;
        environment["Database__ApplyMigrationsOnStartup"] = "false";
        var address = new Uri($"http://127.0.0.1:{GetFreePort()}/");
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        _endpointApiProcess = StartProject(Path.Combine(root, "src", "VertexBPMN.Api", "VertexBPMN.Api.csproj"), "Release", address, environment, _apiLogs);
        await WaitForEndpointAsync(new Uri(address, "api/ready"), _endpointApiProcess, _apiLogs, "Endpoint JWT API");
        var client = new HttpClient { BaseAddress = address };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", IssueToken(secret, "endpoint-reader", tenantId, "ReadOnly"));
        return client;
    }

	public HttpClient CreateApiClient()
	{
		if (_workingDirectory is null)
		{
			throw new InvalidOperationException("The local Studio E2E host has not been initialized.");
		}

		var client = new HttpClient { BaseAddress = ApiBaseAddress };
		client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
			_capacityAdminToken ?? IssueToken(_fixtureSigningKey, "ui-test-user", TenantId, "Admin"));
		client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
		return client;
	}

	public async ValueTask InitializeAsync()
	{
		if (!IsEnabled)
		{
			return;
		}

		try
		{
			await InitializeCoreAsync();
		}
		catch (Exception startupFailure)
		{
			try
			{
				await DisposeAsync();
			}
			catch (Exception cleanupFailure)
			{
				// A broken database connection can also break cleanup. Preserve the
				// original startup failure instead of replacing the actionable cause.
				throw new AggregateException(
					"Local Studio E2E startup and cleanup both failed.", startupFailure, cleanupFailure);
			}
			throw;
		}
	}

	private async Task InitializeCoreAsync()
	{
		RunId = Environment.GetEnvironmentVariable("VERTEXBPMN_STUDIO_E2E_RUN_ID")
				?? Guid.NewGuid().ToString("N");
		_workingDirectory = Directory.CreateTempSubdirectory("VertexBPMN-Studio-E2E-").FullName;

		var repositoryRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
		var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent?.Name ?? "Release";
		_traceability = StudioUseCaseTraceability.Load(repositoryRoot, configuration);
		var apiProject = Path.Combine(repositoryRoot, "src", "VertexBPMN.Api", "VertexBPMN.Api.csproj");
		var studioProject = Path.Combine(repositoryRoot, "src", "VertexBPMN.Studio", "VertexBPMN.Studio.csproj");
		await WriteStudioAccessTokenAsync();

		ApiBaseAddress = new Uri($"http://127.0.0.1:{GetFreePort()}/");
		StudioBaseAddress = CapacityEnabled ? new Uri("http://localhost:5263/") : new Uri($"http://127.0.0.1:{GetFreePort()}/");

		var bpmnConnection = await CreateIsolatedDatabaseAsync(RequiredEnvironment("VERTEXBPMN_E2E_BPMN_CONNECTION"));
		var tenantConnection = await CreateIsolatedDatabaseAsync(RequiredEnvironment("VERTEXBPMN_E2E_TENANT_CONNECTION"));
		var simulationConnection = await CreateIsolatedDatabaseAsync(RequiredEnvironment("VERTEXBPMN_E2E_SIMULATION_CONNECTION"));
		var eventsConnection = await CreateIsolatedDatabaseAsync(RequiredEnvironment("VERTEXBPMN_E2E_EVENTS_CONNECTION"));
		var decisionConnection = await CreateIsolatedDatabaseAsync(RequiredEnvironment("VERTEXBPMN_E2E_DECISION_CONNECTION"));

		var apiEnvironment = BuildApiEnvironment(
			bpmnConnection, tenantConnection, simulationConnection, eventsConnection, decisionConnection);
		var studioEnvironment = BuildStudioEnvironment();
		if (CapacityEnabled)
		{
			await ConfigureCapacityAsync(apiEnvironment, studioEnvironment, bpmnConnection);
		}

		_apiProcess = StartProject(apiProject, configuration, ApiBaseAddress, apiEnvironment, _apiLogs);
		await WaitForEndpointAsync(
			new Uri(ApiBaseAddress, "api/ready"),
			_apiProcess,
			_apiLogs,
			"API readiness");
		await CreateAgentTenantAsync(tenantConnection);

		_studioProcess = StartProject(studioProject, configuration, StudioBaseAddress, studioEnvironment, _studioLogs);
		await WaitForEndpointAsync(
			new Uri(StudioBaseAddress, CapacityEnabled ? "app.css" : "health"),
			_studioProcess,
			_studioLogs,
			"Studio readiness");

		_playwright = await Playwright.CreateAsync();
		var chromiumExecutable = global::Chromium.Path
								 ?? throw new InvalidOperationException(
									 $"No Chromium executable found for {System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier}.");
		Browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
		{
			Headless = true,
			ExecutablePath = chromiumExecutable
		});
	}

	private Dictionary<string, string?> BuildApiEnvironment(
		string bpmnConnection, string tenantConnection, string simulationConnection,
		string eventsConnection, string decisionConnection)
	{
		var apiEnvironment = new Dictionary<string, string?>(StringComparer.Ordinal)
		{
			["ASPNETCORE_ENVIRONMENT"] = "Development",
			["DOTNET_ENVIRONMENT"] = "Development",
			["OperationalMode"] = "Development",
			["PathBase"] = string.Empty,
			["Database__ApplyMigrationsOnStartup"] = "true",
			["ConnectionStrings__BpmnDbContext"] = bpmnConnection,
			["ConnectionStrings__TenantDbContext"] = tenantConnection,
			["ConnectionStrings__SimulationScenarioDbContext"] = simulationConnection,
			["ConnectionStrings__ProcessMiningEvents"] = eventsConnection,
			["ConnectionStrings__DecisionDbContext"] = decisionConnection,
			["ConnectionStrings__DependencyRegistry"] = $"Data Source={Path.Combine(_workingDirectory!, "dependencies.db")}",
			["ConnectionStrings__messaging"] = RequiredEnvironment("VERTEXBPMN_E2E_RABBITMQ_CONNECTION"),
			["Runtime__Outbox__Enabled"] = "true",
			["Runtime__Outbox__Provider"] = "RabbitMq",
			// Trusted test environment: keep the explicit-C# (Roslyn) scriptTask E2E green.
			// Production default is false (Roslyn is not sandboxed); set only for trusted tenants.
			["Runtime__Scripts__AllowCSharp"] = "true",
			["Modules__Telemetry"] = "false",
			["Modules__Plugins"] = "false",
			["Dependencies__Plugins__Enabled"] = "false",
			["Dependencies__Ai__Enabled"] = "false",
			["Dependencies__Mcp__Enabled"] = "false",
			["AdvancedFeatures__SimulationExecution"] = "true",
			["AdvancedFeatures__LiveProcessMigration"] = "true",
			["AdvancedFeatures__CmmnExecution"] = "true",
			["Jwt__Audience"] = "vertexbpmn-api",
			["Jwt__Issuer"] = TokenIssuer,
			["Jwt__SecretKey"] = _fixtureSigningKey,
			["Jwt__UseDevelopmentApiKey"] = "false",
			// The E2E suite runs ~27 tests from 127.0.0.1 in quick succession; the built-in global
			// rate limiter (PermitLimit 120/60s per IP) would 429 legitimate test traffic, so it is
			// effectively disabled for the test host.
			["RateLimiting__PermitLimit"] = "100000",
			["RateLimiting__WindowSeconds"] = "3600"
		};

		if (!CapacityEnabled)
		{
			ConfigureExternalTaskContracts(apiEnvironment);
		}

		return apiEnvironment;
	}

	private void ConfigureExternalTaskContracts(Dictionary<string, string?> apiEnvironment)
	{
		apiEnvironment["ExternalTasks__EnableSchedulingPreview"] = "true";
		apiEnvironment["ExternalTasks__Contracts__0__TenantId"] = TenantId;
		apiEnvironment["ExternalTasks__Contracts__0__Enabled"] = "true";
		apiEnvironment["ExternalTasks__Contracts__0__Topic"] = "agent.contract-review";
		apiEnvironment["ExternalTasks__Contracts__0__Version"] = "contract-review.v1";
		apiEnvironment["ExternalTasks__Contracts__0__AgentProfileRef"] = "contract-reviewer.v1";
		apiEnvironment["ExternalTasks__Contracts__0__AgentProfileVersion"] = "contract-reviewer.v1";
		apiEnvironment["ExternalTasks__Contracts__0__MaxAttempts"] = "2";
		apiEnvironment["ExternalTasks__Contracts__0__MaxDeadlineSeconds"] = "300";
		AddContractField(apiEnvironment, "Inputs", 0, "document", "string", 65536);
		AddContractField(apiEnvironment, "Inputs", 1, "documentId", "string", 256);
		AddContractField(apiEnvironment, "Inputs", 2, "documentVersion", "string", 256);
		var agentOutputs = new[]
		{
			("schemaVersion", "string", 64), ("documentVersion", "string", 256),
			("summary", "string", 4096), ("findings", "string", 65536),
			("uncertainties", "string", 32768), ("requiresHumanReview", "boolean", 1),
			("promptVersion", "string", 128), ("documentHash", "string", 128)
		};
		for (var index = 0; index < agentOutputs.Length; index++)
		{
			AddContractField(apiEnvironment, "Outputs", index, agentOutputs[index].Item1, agentOutputs[index].Item2, agentOutputs[index].Item3);
		}
	}

	private Dictionary<string, string?> BuildStudioEnvironment() => new(StringComparer.Ordinal)
	{
		["ASPNETCORE_ENVIRONMENT"] = "UiTest",
		["DOTNET_ENVIRONMENT"] = "UiTest",
		["ApiBaseUrl"] = ApiBaseAddress.ToString(),
		["StudioAuthentication__UiTestEnabled"] = "true",
		["StudioAuthentication__UiTestAccessTokenFile"] = StudioTokenFile,
		["StudioHttpsRedirection__Enabled"] = "false",
		["Logging__EventLog__LogLevel__Default"] = "None"
	};

	private string IssueToken(string secret, string subject, string tenantId, string role)
	{
		Claim[] claims = [new("sub", subject), new("tenant_id", tenantId), new(ClaimTypes.Role, role)];
		var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
		var token = new JwtSecurityToken(TokenIssuer, "vertexbpmn-api", claims,
			expires: DateTime.UtcNow.AddMinutes(10), signingCredentials: new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256));
		return new JwtSecurityTokenHandler().WriteToken(token);
	}

	private async Task WriteStudioAccessTokenAsync()
	{
		var temporaryFile = Path.Combine(_workingDirectory!, Path.GetRandomFileName());
		var token = IssueToken(_fixtureSigningKey, "ui-test-user", TenantId, _modelingRole);
		await File.WriteAllTextAsync(temporaryFile, token, TestContext.Current.CancellationToken);
		File.Move(temporaryFile, StudioTokenFile, overwrite: true);
	}

	private static void AddContractField(
		Dictionary<string, string?> environment, string direction, int index, string name, string type, int maxLength)
	{
		var prefix = $"ExternalTasks__Contracts__0__{direction}__{index}";
		environment[$"{prefix}__Name"] = name;
		environment[$"{prefix}__Type"] = type;
		environment[$"{prefix}__Required"] = "true";
		environment[$"{prefix}__MaxLength"] = maxLength.ToString(System.Globalization.CultureInfo.InvariantCulture);
		environment[$"{prefix}__AllowExternalTransfer"] = "true";
	}

	private async Task CreateAgentTenantAsync(string connectionString)
	{
		await using var connection = new NpgsqlConnection(connectionString);
		await connection.OpenAsync();
		await using var command = connection.CreateCommand();
		command.CommandText = """
            INSERT INTO "Tenants" ("Id", "Name", "Description", "CreatedAt")
            VALUES (@id, @name, @description, @createdAt)
            ON CONFLICT ("Id") DO NOTHING;
            """;
		command.Parameters.AddWithValue("id", TenantId);
		command.Parameters.AddWithValue("name", AgentTenantName);
		command.Parameters.AddWithValue("description", "Isolated external-agent Studio E2E tenant");
		command.Parameters.AddWithValue("createdAt", DateTime.UtcNow);
		await command.ExecuteNonQueryAsync();
	}

	public async ValueTask DisposeAsync()
	{
		Exception? databaseCleanupFailure = null;
		try
		{
			foreach (var page in _browserArtifactSessions.Keys)
			{
				await ClosePageAsync(page);
			}

			await ExecuteCleanupRequestsAsync();

			if (Browser is not null)
			{
				await Browser.CloseAsync();
			}
		}
		finally
		{
			_playwright?.Dispose();
			await StopProcessAsync(_studioProcess);
            await StopProcessAsync(_endpointApiProcess);
			await StopProcessAsync(_apiProcess);
			await Task.Delay(TimeSpan.FromSeconds(2));

			try
			{
				await DropIsolatedDatabasesAsync();
			}
			catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException)
			{
				databaseCleanupFailure = exception;
			}

			if (!string.IsNullOrWhiteSpace(_workingDirectory) && Directory.Exists(_workingDirectory))
			{
				await TryDeleteWorkingDirectoryAsync(_workingDirectory);
			}
		}

		if (databaseCleanupFailure is not null)
		{
			throw new InvalidOperationException("Persistent Real-E2E database cleanup failed.", databaseCleanupFailure);
		}
	}

	[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100", Justification = "Identifiers are validated to ASCII letters/digits/underscore before being interpolated into PostgreSQL DDL.")]
	private async Task<string> CreateIsolatedDatabaseAsync(string sourceConnectionString)
	{
		var source = new NpgsqlConnectionStringBuilder(sourceConnectionString);
		if (string.IsNullOrWhiteSpace(source.Database))
		{
			throw new InvalidOperationException("Every local Real-E2E PostgreSQL connection must specify a database.");
		}

		var databaseName = $"{source.Database}_e2e_{RunId}";
		if (databaseName.Length > 63)
		{
			throw new InvalidOperationException($"The isolated PostgreSQL database name '{databaseName}' exceeds 63 characters.");
		}

		if (databaseName.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
		{
			throw new InvalidOperationException($"The isolated PostgreSQL database name '{databaseName}' contains unsupported characters.");
		}

		if (string.IsNullOrWhiteSpace(source.Username))
		{
			throw new InvalidOperationException("Every local Real-E2E PostgreSQL connection must specify a username.");
		}

		var username = source.Username;

		var maintenance = new NpgsqlConnectionStringBuilder(sourceConnectionString)
		{
			Database = "postgres",
			Pooling = false,
			Timeout = 30
		};
		var wslcContainer = Environment.GetEnvironmentVariable("VERTEXBPMN_STUDIO_E2E_WSLC_POSTGRES_CONTAINER");
		if (!string.IsNullOrWhiteSpace(wslcContainer))
		{
			await RunWslcAsync("exec", wslcContainer, "createdb", "-U", username, databaseName);
		}
		else
		{
			await using var connection = new NpgsqlConnection(maintenance.ConnectionString);
			await connection.OpenAsync();
			await using var command = connection.CreateCommand();
			command.CommandText = $"CREATE DATABASE \"{databaseName}\"";
			try
			{
				await command.ExecuteNonQueryAsync();
			}
			catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InsufficientPrivilege)
			{
				throw new InvalidOperationException(
					$"PostgreSQL user '{source.Username}' needs CREATEDB permission for isolated local Real-E2E databases.",
					exception);
			}
		}

		_isolatedDatabases.Add(new(databaseName, maintenance.ConnectionString, username));
		source.Database = databaseName;
		return source.ConnectionString;
	}

	private async Task DropIsolatedDatabasesAsync()
	{
		if (_isolatedDatabases.Count == 0)
		{
			return;
		}

		NpgsqlConnection.ClearAllPools();
		var cleanupLog = new List<string>();
		foreach (var database in _isolatedDatabases.AsEnumerable().Reverse())
		{
			Exception? lastFailure = null;
			for (var attempt = 1; attempt <= 3; attempt++)
			{
				try
				{
					await DropAndVerifyDatabaseAsync(database);
					cleanupLog.Add($"Dropped and verified absent: {database.Name} (attempt {attempt})");
					lastFailure = null;
					await Task.Delay(TimeSpan.FromMilliseconds(500));
					break;
				}
				catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException)
				{
					lastFailure = exception;
					if (attempt < 3)
					{
						NpgsqlConnection.ClearAllPools();
						await Task.Delay(TimeSpan.FromSeconds(attempt));
					}
				}
			}

			if (lastFailure is not null)
			{
				throw new InvalidOperationException(
					$"Could not clean up isolated PostgreSQL database '{database.Name}' after three attempts.",
					lastFailure);
			}
		}

		var artifactRoot = Environment.GetEnvironmentVariable("VERTEXBPMN_STUDIO_E2E_ARTIFACTS")
						   ?? Path.Combine(_workingDirectory!, "artifacts");
		Directory.CreateDirectory(artifactRoot);
		await File.WriteAllLinesAsync(Path.Combine(artifactRoot, "database-cleanup.log"), cleanupLog);
		_isolatedDatabases.Clear();
	}

	[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA2100", Justification = "Database identifiers are validated to ASCII letters/digits/underscore before being interpolated into PostgreSQL DDL.")]
	private static async Task DropAndVerifyDatabaseAsync(IsolatedDatabase database)
	{
		var wslcContainer = Environment.GetEnvironmentVariable("VERTEXBPMN_STUDIO_E2E_WSLC_POSTGRES_CONTAINER");
		if (!string.IsNullOrWhiteSpace(wslcContainer))
		{
			await RunWslcAsync(
				"exec", wslcContainer, "dropdb", "-U", database.Username,
				"--if-exists", "--force", database.Name);
			var exists = await RunWslcAsync(
				"exec", wslcContainer, "psql", "-U", database.Username, "-d", "postgres",
				"-tAc", $"SELECT 1 FROM pg_database WHERE datname='{database.Name}'");
			if (string.Equals(exists.Trim(), "1", StringComparison.Ordinal))
			{
				throw new InvalidOperationException($"Isolated PostgreSQL database '{database.Name}' still exists after cleanup.");
			}

			return;
		}

		await using var connection = new NpgsqlConnection(database.MaintenanceConnectionString);
		await connection.OpenAsync();
		await using (var drop = connection.CreateCommand())
		{
			drop.CommandText = $"DROP DATABASE IF EXISTS \"{database.Name}\" WITH (FORCE)";
			await drop.ExecuteNonQueryAsync();
		}

		await using var verify = connection.CreateCommand();
		verify.CommandText = "SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = @name)";
		verify.Parameters.AddWithValue("name", database.Name);
		var stillExists = (bool)(await verify.ExecuteScalarAsync() ?? true);
		if (stillExists)
		{
			throw new InvalidOperationException($"Isolated PostgreSQL database '{database.Name}' still exists after cleanup.");
		}
	}

	private static async Task<string> RunWslcAsync(params string[] arguments)
	{
		var startInfo = new ProcessStartInfo("wslc.exe")
		{
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			CreateNoWindow = true
		};
		foreach (var argument in arguments)
		{
			startInfo.ArgumentList.Add(argument);
		}

		using var process = Process.Start(startInfo)
							?? throw new InvalidOperationException("Could not start wslc.exe for PostgreSQL test-database management.");
		var standardOutput = process.StandardOutput.ReadToEndAsync();
		var standardError = process.StandardError.ReadToEndAsync();
		await WaitForExitWithTimeoutAsync(process);

		var output = await standardOutput;
		var error = await standardError;
		if (process.ExitCode != 0)
		{
			throw new InvalidOperationException(
				$"wslc.exe exited with code {process.ExitCode}: {string.Join(' ', arguments)}. {error}".Trim());
		}

		return output;
	}

	private static async Task WaitForExitWithTimeoutAsync(Process process)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		try
		{
			await process.WaitForExitAsync(timeout.Token);
		}
		catch (OperationCanceledException operationCanceled)
		{
			try
			{ process.Kill(entireProcessTree: true); }
			catch (InvalidOperationException)
			{
				// The wslc.exe process already exited concurrently with the timeout.
			}
			throw new InvalidOperationException(
				"wslc.exe timed out while managing an isolated PostgreSQL database.", operationCanceled);
		}
	}

	private async Task ExecuteCleanupRequestsAsync()
	{
		if (_workingDirectory is null || ApiBaseAddress is null)
		{
			return;
		}

		using var client = CreateApiClient();
		await ExecuteProcessDefinitionCleanupsAsync(client);
		await ExecuteApiCleanupRequestsAsync(client);
	}

	private async Task ExecuteProcessDefinitionCleanupsAsync(HttpClient client)
	{
		while (_processDefinitionCleanups.TryPop(out var processCleanup))
		{
			var query = $"api/repository?key={Uri.EscapeDataString(processCleanup.ProcessKey)}";
			if (!string.IsNullOrWhiteSpace(processCleanup.TenantId))
			{
				query += $"&tenantId={Uri.EscapeDataString(processCleanup.TenantId)}";
			}

			try
			{
				var definitions = await client.GetFromJsonAsync<JsonElement[]>(query) ?? [];
				foreach (var definition in definitions)
				{
					var id = definition.GetProperty("id").GetGuid();
					var deleteUri = $"api/repository/{id}";
					if (!string.IsNullOrWhiteSpace(processCleanup.TenantId))
					{
						deleteUri += $"?tenantId={Uri.EscapeDataString(processCleanup.TenantId)}";
					}

					using var response = await client.DeleteAsync(deleteUri);
					if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
					{
						_apiLogs.Enqueue($"Cleanup DELETE {deleteUri} returned HTTP {(int)response.StatusCode}.");
					}
				}
			}
			catch (HttpRequestException exception)
			{
				_apiLogs.Enqueue($"Cleanup process {processCleanup.ProcessKey} failed: {exception.Message}");
			}
		}
	}

	private async Task ExecuteApiCleanupRequestsAsync(HttpClient client)
	{
		while (_cleanupRequests.TryPop(out var cleanup))
		{
			using var request = new HttpRequestMessage(cleanup.Method, cleanup.RelativeUri);
			if (!string.IsNullOrWhiteSpace(cleanup.TenantId))
			{
				request.Headers.Add("X-Tenant-Id", cleanup.TenantId);
			}

			try
			{
				using var response = await client.SendAsync(request);
				if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
				{
					_apiLogs.Enqueue(
						$"Cleanup {cleanup.Method} {cleanup.RelativeUri} returned HTTP {(int)response.StatusCode}.");
				}
			}
			catch (HttpRequestException exception)
			{
				_apiLogs.Enqueue($"Cleanup {cleanup.Method} {cleanup.RelativeUri} failed: {exception.Message}");
			}
		}
	}

	private string GetScenarioArtifactDirectory(string scenarioName)
	{
		var root = Environment.GetEnvironmentVariable("VERTEXBPMN_STUDIO_E2E_ARTIFACTS")
				   ?? Path.Combine(_workingDirectory!, "artifacts");
		var invalidCharacters = Path.GetInvalidFileNameChars();
		var safeName = new string(scenarioName.Select(character =>
			invalidCharacters.Contains(character) ? '-' : character).ToArray());
		return Path.Combine(root, safeName);
	}

	private Process StartProject(
		string project,
		string configuration,
		Uri address,
		IReadOnlyDictionary<string, string?> environment,
		ConcurrentQueue<string> logs)
	{
		var dotnetHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
		if (string.IsNullOrWhiteSpace(dotnetHost))
		{
			dotnetHost = "dotnet";
		}

		var startInfo = new ProcessStartInfo(dotnetHost)
		{
			WorkingDirectory = _workingDirectory!,
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			CreateNoWindow = true
		};
		string[] arguments = ["run", "--project", project, "--configuration", configuration,
			"--no-build", "--no-restore", "--no-launch-profile", "--urls", address.ToString()];
		if (CapacityEnabled)
		{
			var assemblyName = Path.GetFileNameWithoutExtension(project);
			var studio = RequiredEnvironment("VERTEXBPMN_CAPACITY_STUDIO_PUBLISH");
			startInfo.WorkingDirectory = assemblyName == "VertexBPMN.Studio" ? studio : Path.GetFullPath(Path.Combine(studio, "..", "api"));
			arguments = [Path.Combine(startInfo.WorkingDirectory, assemblyName + ".dll"), "--urls", address.ToString()];
		}
		foreach (var argument in arguments)
		{
			startInfo.ArgumentList.Add(argument);
		}

		foreach (var (key, value) in environment)
		{
			startInfo.Environment[key] = value;
		}

		var process = Process.Start(startInfo)
					  ?? throw new InvalidOperationException($"Could not start {Path.GetFileNameWithoutExtension(project)}.");
		process.OutputDataReceived += (_, args) => EnqueueLog(logs, args.Data);
		process.ErrorDataReceived += (_, args) => EnqueueLog(logs, args.Data);
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
		return process;
	}

	private static async Task WaitForEndpointAsync(
		Uri endpoint,
		Process process,
		ConcurrentQueue<string> logs,
		string description)
	{
		// Readiness includes a real RabbitMQ handshake. A very short HTTP timeout
		// cancels the health-check token and turns a healthy broker into a false negative.
		using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
		string? lastResponse = null;
		var timeout = TimeSpan.FromSeconds(120);
		var started = Stopwatch.StartNew();
		while (started.Elapsed < timeout)
		{
			if (process.HasExited)
			{
				throw new InvalidOperationException(
					$"{description} process exited with code {process.ExitCode}.{Environment.NewLine}{string.Join(Environment.NewLine, logs)}");
			}

			try
			{
				using var response = await client.GetAsync(endpoint);
				lastResponse = await response.Content.ReadAsStringAsync();
				if (response.IsSuccessStatusCode)
				{
					return;
				}
			}
			catch (HttpRequestException exception)
			{
				lastResponse = exception.Message;
			}
			catch (TaskCanceledException exception)
			{
				lastResponse = exception.Message;
			}

			await Task.Delay(TimeSpan.FromMilliseconds(500));
		}

		throw new TimeoutException(
			$"{description} did not become ready at {endpoint}. Last response: {lastResponse}{Environment.NewLine}" +
			string.Join(Environment.NewLine, logs));
	}

	private static async Task TryDeleteWorkingDirectoryAsync(string directory)
	{
		var attempt = 0;
		while (attempt < 20)
		{
			try
			{
				Directory.Delete(directory, recursive: true);
				return;
			}
			catch (IOException)
			{
				// The directory is still locked by a just-terminated process; retry.
			}
			catch (UnauthorizedAccessException)
			{
				// The directory is still locked by a just-terminated process; retry.
			}

			attempt++;
			if (attempt < 20)
			{
				await Task.Delay(100);
			}
		}
	}

	private static async Task StopProcessAsync(Process? process)
	{
		if (process is null)
		{
			return;
		}

		try
		{
			if (!process.HasExited)
			{
				process.Kill(entireProcessTree: true);
				await process.WaitForExitAsync();
			}
		}
		catch (InvalidOperationException)
		{
			// The process already exited between the checks.
		}
		finally
		{
			process.Dispose();
		}
	}

	private static void EnqueueLog(ConcurrentQueue<string> logs, string? line)
	{
		if (string.IsNullOrWhiteSpace(line))
		{
			return;
		}

		logs.Enqueue(line);
		while (logs.Count > 2_000)
		{
			logs.TryDequeue(out _);
		}
	}

	private static string RequiredEnvironment(string name) =>
		Environment.GetEnvironmentVariable(name)
		?? throw new InvalidOperationException(
			$"Required local E2E setting '{name}' is missing. Start the suite through scripts/test-studio-e2e.ps1.");

	private static int GetFreePort()
	{
		using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}

	private sealed record BrowserArtifactSession(string ScenarioName, IBrowserContext Context, string SessionId)
	{
		public ConcurrentQueue<string> BrowserConsole { get; } = new();

		public ConcurrentQueue<string> FailedRequests { get; } = new();
	}

	private sealed record ApiCleanupRequest(HttpMethod Method, string RelativeUri, string? TenantId);

	private sealed record ProcessDefinitionCleanup(string ProcessKey, string? TenantId);

	private sealed record IsolatedDatabase(string Name, string MaintenanceConnectionString, string Username);
}
