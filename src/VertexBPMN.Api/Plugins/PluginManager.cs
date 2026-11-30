using System.Collections.Concurrent;
using System.Reflection;

namespace VertexBPMN.Api.Plugins;
internal sealed class PluginManager : IPluginManager, IDisposable
{
	private readonly ILogger<PluginManager> _logger;
	private readonly IServiceProvider _serviceProvider;
	private readonly IConfiguration _configuration;
	private readonly ConcurrentDictionary<string, LoadedPlugin> _loadedPlugins = new(StringComparer.Ordinal);
	private readonly ConcurrentDictionary<string, PluginExtensionPoint> _extensionPoints = new(StringComparer.Ordinal);
	private int _changingPlugins;
	private readonly PluginSecurityManager _securityManager;
	public PluginManager(ILogger<PluginManager> logger, IServiceProvider serviceProvider, IConfiguration configuration)
	{
		_logger = logger;
		_serviceProvider = serviceProvider;
		_configuration = configuration;
		_securityManager = new PluginSecurityManager(configuration);
		// Register default extension points
		InitializeDefaultExtensionPoints();
	}

	public int LoadedPluginCount => _loadedPlugins.Count;

	public async Task<PluginLoadResult> LoadPluginAsync(string pluginPath)
	{
		if (Interlocked.Exchange(ref _changingPlugins, 1) != 0)
		{
			return new PluginLoadResult { Error = "Another plugin load or unload is in progress." };
		}
		try
		{
			var verified = await _securityManager.VerifyAsync(pluginPath);
			if (_loadedPlugins.ContainsKey(verified.Metadata.Id))
			{
				return new PluginLoadResult { Error = $"Plugin {verified.Metadata.Id} is already loaded." };
			}
			var dependencies = await ValidatePluginDependenciesAsync(verified.Metadata);
			if (!dependencies.IsValid)
			{
				return new PluginLoadResult { Error = dependencies.Reason };
			}
			return await ActivateVerifiedAsync(verified);
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Error loading plugin from path: {PluginPath}", pluginPath);
			return new PluginLoadResult
			{
				Success = false,
				Error = ex.Message
			};
		}
		finally
		{
			Volatile.Write(ref _changingPlugins, 0);
		}
	}

	private async Task<PluginLoadResult> ActivateVerifiedAsync(PluginSecurityManager.VerifiedPlugin verified)
	{
		var metadata = verified.Metadata;
		var context = new PluginAssemblyLoadContext(metadata.Id);
		IPlugin? instance = null;
		LoadedPlugin? loaded = null;
		try
		{
			await using var stream = new MemoryStream(verified.AssemblyBytes, writable: false);
			var assembly = context.LoadFromStream(stream);
			instance = await CreatePluginInstanceAsync(assembly) ?? throw new InvalidDataException("Failed to create plugin instance.");
			var services = new PluginServiceContainer();
			await instance.RegisterServicesAsync(services);
			loaded = CreateLoadedPlugin(metadata, instance, assembly, context, services);
			await instance.InitializeAsync(CreatePluginContext(loaded));
			await RegisterPluginExtensionPointsAsync(loaded);
			var info = CreatePluginInfo(loaded);
			_loadedPlugins[metadata.Id] = loaded;
			return new PluginLoadResult { Success = true, PluginId = metadata.Id, PluginInfo = info };
		}
		catch
		{
			try
			{
				if (loaded is not null)
				{
					await UnregisterPluginExtensionPointsAsync(loaded);
					await loaded.Instance.ShutdownAsync();
				}
			}
			finally
			{
				DisposePlugin(instance, context);
			}
			throw;
		}
	}

	private static void DisposePlugin(IPlugin? instance, PluginAssemblyLoadContext context)
	{
		try
		{
			(instance as IDisposable)?.Dispose();
		}
		finally
		{
			context.Unload();
		}
	}

	private static LoadedPlugin CreateLoadedPlugin(PluginMetadata metadata, IPlugin instance, Assembly assembly, PluginAssemblyLoadContext context, PluginServiceContainer services) => new()
	{
		Id = metadata.Id,
		Metadata = metadata,
		Instance = instance,
		Assembly = assembly,
		AssemblyContext = context,
		ServiceContainer = services,
		LoadedAt = DateTime.UtcNow,
		IsEnabled = true,
		Status = PluginStatus.Loaded
	};

	public async Task<bool> UnloadPluginAsync(string pluginId)
	{
		if (Interlocked.Exchange(ref _changingPlugins, 1) != 0)
		{
			return false;
		}
		try
		{
			if (!_loadedPlugins.TryRemove(pluginId, out var loadedPlugin))
			{
				_logger.LogWarning("Plugin {PluginId} not found for unloading", pluginId);
				return false;
			}

			if (_logger.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Information))
			{
				_logger.LogInformation("Unloading plugin {PluginId}", pluginId);
			}
			try
			{
				await loadedPlugin.Instance.ShutdownAsync();
			}
			finally
			{
				await UnregisterPluginExtensionPointsAsync(loadedPlugin);
				DisposePlugin(loadedPlugin.Instance, loadedPlugin.AssemblyContext);
			}

			if (_logger.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Information))
			{
				_logger.LogInformation("Plugin {PluginId} unloaded successfully", pluginId);
			}
			return true;
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Error unloading plugin {PluginId}", pluginId);
			return false;
		}
		finally
		{
			Volatile.Write(ref _changingPlugins, 0);
		}
	}

	public async Task<List<PluginInfo>> GetLoadedPluginsAsync()
	{
		return await Task.FromResult(_loadedPlugins.Values.Select(CreatePluginInfo).ToList());
	}

	public async Task<PluginInfo?> GetPluginInfoAsync(string pluginId)
	{
		if (_loadedPlugins.TryGetValue(pluginId, out var loadedPlugin))
		{
			return await Task.FromResult(CreatePluginInfo(loadedPlugin));
		}

		return null;
	}

	public async Task<bool> EnablePluginAsync(string pluginId)
	{
		try
		{
			if (_loadedPlugins.TryGetValue(pluginId, out var loadedPlugin))
			{
				if (!loadedPlugin.IsEnabled)
				{
					loadedPlugin.IsEnabled = true;
					loadedPlugin.Status = PluginStatus.Enabled;
					await loadedPlugin.Instance.EnableAsync();
					if (_logger.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Information))
					{
						_logger.LogInformation("Plugin {PluginId} enabled", pluginId);
					}
				}

				return true;
			}

			return false;
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Error enabling plugin {PluginId}", pluginId);
			return false;
		}
	}

	public async Task<bool> DisablePluginAsync(string pluginId)
	{
		try
		{
			if (_loadedPlugins.TryGetValue(pluginId, out var loadedPlugin))
			{
				if (loadedPlugin.IsEnabled)
				{
					loadedPlugin.IsEnabled = false;
					loadedPlugin.Status = PluginStatus.Disabled;
					await loadedPlugin.Instance.DisableAsync();
					if (_logger.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Information))
					{
						_logger.LogInformation("Plugin {PluginId} disabled", pluginId);
					}
				}

				return true;
			}

			return false;
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Error disabling plugin {PluginId}", pluginId);
			return false;
		}
	}

	public async Task<T?> GetPluginServiceAsync<T>(string pluginId)
		where T : class
	{
		if (_loadedPlugins.TryGetValue(pluginId, out var loadedPlugin) && loadedPlugin.IsEnabled)
		{
			return await Task.FromResult(loadedPlugin.ServiceContainer.GetService<T>());
		}

		return null;
	}

	public Task<PluginExecutionResult> ExecutePluginMethodAsync(string pluginId, string methodName, params object[] parameters)
		=> ExecutePluginMethodAsync(pluginId, methodName, parameters, CancellationToken.None);

	public async Task<PluginExecutionResult> ExecutePluginMethodAsync(string pluginId, string methodName, object[] parameters, CancellationToken cancellationToken)
	{
		try
		{
			if (!_loadedPlugins.TryGetValue(pluginId, out var loadedPlugin))
			{
				return new PluginExecutionResult
				{
					Success = false,
					Error = $"Plugin {pluginId} not found"};
			}

			if (!loadedPlugin.IsEnabled)
			{
				return new PluginExecutionResult
				{
					Success = false,
					Error = $"Plugin {pluginId} is disabled"};
			}

			// Security check
			if (!PluginSecurityManager.CanExecuteMethod(methodName))
			{
				return new PluginExecutionResult
				{
					Success = false,
					Error = $"Security policy prevents execution of method {methodName}"};
			}

			var result = await loadedPlugin.Instance.ExecuteMethodAsync(methodName, parameters, cancellationToken);
			return new PluginExecutionResult
			{
				Success = true,
				Result = result
			};
		}
		catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
		{
			_logger.LogError(ex, "Error executing method {MethodName} in plugin {PluginId}", methodName, pluginId);
			return new PluginExecutionResult
			{
				Success = false,
				Error = ex.Message
			};
		}
	}

	public async Task<List<PluginExtensionPoint>> GetAvailableExtensionPointsAsync()
	{
		return await Task.FromResult(_extensionPoints.Values.ToList());
	}

	public async Task<bool> RegisterExtensionPointAsync(PluginExtensionPoint extensionPoint)
	{
		try
		{
			_extensionPoints[extensionPoint.Id] = extensionPoint;
			if (_logger.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Debug))
			{
				_logger.LogDebug("Extension point {ExtensionPointId} registered", extensionPoint.Id);
			}
			return await Task.FromResult(true);
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Error registering extension point {ExtensionPointId}", extensionPoint.Id);
			return false;
		}
	}

	// Helper methods
	private void InitializeDefaultExtensionPoints()
	{
		var defaultExtensionPoints = CreateDefaultExtensionPoints();
		foreach (var extensionPoint in defaultExtensionPoints)
		{
			_extensionPoints[extensionPoint.Id] = extensionPoint;
		}
	}

	private static PluginExtensionPoint[] CreateDefaultExtensionPoints() =>
	[
		CreateDefaultExtensionPoint("process-execution-listener", "Process Execution Listener", "Listen to process execution events", typeof(IProcessExecutionListener), "eventType"),
		CreateDefaultExtensionPoint("activity-behavior", "Custom Activity Behavior", "Implement custom activity behaviors", typeof(ICustomActivityBehavior), "activityType"),
		CreateDefaultExtensionPoint("variable-resolver", "Variable Resolver", "Resolve custom variable expressions", typeof(IVariableResolver)),
		CreateDefaultExtensionPoint("connector", "External System Connector", "Connect to external systems", typeof(IExternalConnector), "systemType")
	];

	private static PluginExtensionPoint CreateDefaultExtensionPoint(string id, string name, string description, Type interfaceType, string? parameterName = null)
	{
		var parameters = new Dictionary<string, PluginParameter>(StringComparer.Ordinal);
		if (parameterName is not null)
		{
			parameters.Add(parameterName, new PluginParameter { Name = parameterName, Type = "string", Required = true });
		}

		return new PluginExtensionPoint { Id = id, Name = name, Description = description, InterfaceType = interfaceType.FullName!, Parameters = parameters };
	}

	private async Task<ValidationResult> ValidatePluginDependenciesAsync(PluginMetadata metadata)
	{
		try
		{
			foreach (var dependency in metadata.Dependencies)
			{
				if (dependency.Required)
				{
					// Check if dependency is available
					var isDependencyAvailable = await CheckDependencyAvailabilityAsync(dependency);
					if (!isDependencyAvailable)
					{
						return new ValidationResult
						{
							IsValid = false,
							Reason = $"Required dependency not available: {dependency.Name} {dependency.Version}"};
					}
				}
			}

			return new ValidationResult
			{
				IsValid = true
			};
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Error validating plugin dependencies");
			return new ValidationResult
			{
				IsValid = false,
				Reason = ex.Message
			};
		}
	}

	private static async Task<bool> CheckDependencyAvailabilityAsync(PluginDependency dependency)
	{
		await Task.CompletedTask;
		var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(candidate => string.Equals(candidate.GetName().Name, dependency.Name, StringComparison.OrdinalIgnoreCase));
		if (assembly is null)
		{
			return false;
		}

		return !Version.TryParse(dependency.Version, out var requiredVersion) || (assembly.GetName().Version is { } loadedVersion && loadedVersion >= requiredVersion);
	}

	private async Task<IPlugin?> CreatePluginInstanceAsync(Assembly assembly)
	{
		try
		{
			var pluginType = assembly.GetTypes().FirstOrDefault(t => typeof(IPlugin).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract);
			if (pluginType == null)
			{
				_logger.LogError("No plugin implementation found in assembly");
				return null;
			}

			var instance = Activator.CreateInstance(pluginType) as IPlugin;
			return await Task.FromResult(instance);
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Error creating plugin instance");
			return null;
		}
	}

	private PluginContext CreatePluginContext(LoadedPlugin loadedPlugin)
	{
		return new PluginContext
		{
			PluginId = loadedPlugin.Id,
			ServiceProvider = _serviceProvider,
			Configuration = _configuration,
			Logger = _logger,
			ExtensionPoints = _extensionPoints.Values.ToList()
		};
	}

	private async Task RegisterPluginExtensionPointsAsync(LoadedPlugin loadedPlugin)
	{
		var pluginExtensionPoints = await loadedPlugin.Instance.GetExtensionPointsAsync();
		foreach (var extensionPoint in pluginExtensionPoints)
		{
			extensionPoint.ProviderId = loadedPlugin.Id;
			if (!_extensionPoints.TryAdd(extensionPoint.Id, extensionPoint))
			{
				throw new InvalidDataException($"Plugin extension point '{extensionPoint.Id}' is already registered.");
			}
		}
	}

	private async Task UnregisterPluginExtensionPointsAsync(LoadedPlugin loadedPlugin)
	{
		try
		{
			var pluginExtensionPoints = _extensionPoints.Values.Where(ep => ep.ProviderId == loadedPlugin.Id).ToList();
			foreach (var extensionPointId in pluginExtensionPoints.Select(extensionPoint => extensionPoint.Id))
			{
				_extensionPoints.TryRemove(extensionPointId, out _);
				if (_logger.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Debug))
				{
					_logger.LogDebug("Unregistered extension point {ExtensionPointId} from plugin {PluginId}", extensionPointId, loadedPlugin.Id);
				}
			}

			await Task.CompletedTask; // Satisfy async requirement
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Error unregistering extension points for plugin {PluginId}", loadedPlugin.Id);
		}
	}

	private PluginInfo CreatePluginInfo(LoadedPlugin loadedPlugin)
	{
		return new PluginInfo
		{
			Id = loadedPlugin.Id,
			Name = loadedPlugin.Metadata.Name,
			Version = loadedPlugin.Metadata.Version,
			Description = loadedPlugin.Metadata.Description,
			Author = loadedPlugin.Metadata.Author,
			IsEnabled = loadedPlugin.IsEnabled,
			Status = loadedPlugin.Status,
			LoadedAt = loadedPlugin.LoadedAt,
			Dependencies = loadedPlugin.Metadata.Dependencies,
			ExtensionPoints = _extensionPoints.Values.Where(ep => ep.ProviderId == loadedPlugin.Id).ToList()
		};
	}

	public void Dispose()
	{
		// Unload all plugins
		var pluginIds = _loadedPlugins.Keys.ToList();
		foreach (var pluginId in pluginIds)
		{
			try
			{
				UnloadPluginAsync(pluginId).GetAwaiter().GetResult();
			}
			catch (Exception ex)
			{
				_logger.LogError(ex, "Error during plugin cleanup: {PluginId}", pluginId);
			}
		}

	}
}
