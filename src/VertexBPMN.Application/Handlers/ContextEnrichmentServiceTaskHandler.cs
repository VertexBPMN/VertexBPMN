using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;
using VertexBPMN.Application.Extensions;
using VertexBPMN.Domain.Exceptions;
using VertexBPMN.Domain.Interfaces;

namespace VertexBPMN.Application.Handlers;

/// <summary>
/// Context enrichment service task handler that fetches and integrates external data sources
/// to enhance process variables with additional context information from APIs, databases, or services.
/// </summary>
public class ContextEnrichmentServiceTaskHandler : ITenantServiceTaskHandler
{
	private readonly HttpClient _httpClient;
	private readonly ILogger<ContextEnrichmentServiceTaskHandler> _logger;
	private readonly Tracer _tracer;
	private readonly IServiceScopeFactory? _scopes;
	private const int MaxSourceBytes = 1024 * 1024;

	public ContextEnrichmentServiceTaskHandler(HttpClient httpClient, ILogger<ContextEnrichmentServiceTaskHandler> logger, TracerProvider tracerProvider)
		: this(httpClient, logger, tracerProvider, null) { }

	public ContextEnrichmentServiceTaskHandler(HttpClient httpClient, ILogger<ContextEnrichmentServiceTaskHandler> logger, TracerProvider tracerProvider, IServiceScopeFactory? scopes)
	{
		_scopes = scopes;
		_httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
		_logger = logger ?? throw new ArgumentNullException(nameof(logger));
		_tracer = (tracerProvider ?? TracerProvider.Default).GetTracer("VertexBPMN.ContextEnrichment");
	}

	/// <summary>
	/// Executes context enrichment by fetching data from external sources and merging it into process variables.
	/// </summary>
	public Task ExecuteAsync(IDictionary<string, string> attributes, IDictionary<string, object> variables, CancellationToken ct = default)
		=> ExecuteAsync(null, attributes, variables, ct);

	public async Task ExecuteAsync(string? tenantId, IDictionary<string, string> attributes, IDictionary<string, object> variables, CancellationToken cancellationToken)
	{
		using var span = _tracer.StartActiveSpan("ContextEnrichment.ExecuteTask");
		var config = ParseConfiguration(attributes);
		try
		{
			if (!string.IsNullOrWhiteSpace(config.TransformExpression))
			{
				FeelEvaluator.ValidateExpression(config.TransformExpression);
			}
			var source = config.SourceType.ToLowerInvariant();
			span.SetAttribute("context.source_type", source);
			var data = source switch
			{
				"api" or "rest" => await ReadRestAsync(config, variables, cancellationToken),
				"file" or "filesystem" => await ReadFileAsync(config.SourceUrl, cancellationToken),
				"database" or "db" => await ReadDatabaseAsync(RequiredTenant(tenantId), config, variables, cancellationToken),
				"memory" or "cache" => ReadCache(RequiredTenant(tenantId), config.CacheKey),
				"composite" => await ReadCompositeAsync(RequiredTenant(tenantId), config, variables, cancellationToken),
				"mock" => new Dictionary<string, object>(StringComparer.Ordinal)
				{
					["dataType"] = config.DataType, ["entityId"] = variables.GetValueOrDefault("entityId", string.Empty)?.ToString() ?? string.Empty,
					["enrichmentSource"] = "mock", ["enrichedAt"] = DateTime.UtcNow
				},
				_ => throw new ServiceTaskExecutionException($"Unsupported context source '{source}'.")
			};
			var result = Transform(data, config);
			if (source == "mock" && config.MergeStrategy == "replace")
			{
				variables[config.ResultVariable] = JsonSerializer.Serialize(result, JsonOptions);
			}
			else
			{
				MergeEnrichedData(result, config, variables);
			}
			span.SetStatus(Status.Ok);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			span.SetStatus(Status.Error);
			_logger.LogWarning("Context enrichment from {SourceType} failed ({ExceptionType})", config.SourceType, ex.GetType().Name);
			if (config.FailOnError)
			{
				throw new ServiceTaskExecutionException("Context enrichment failed. " + ex.Message, ex);
			}
			variables[config.ResultVariable] = new Dictionary<string, object>(StringComparer.Ordinal) { ["error"] = ex.Message };
		}
	}

	private static string RequiredTenant(string? tenant) => !string.IsNullOrWhiteSpace(tenant)
		? tenant : throw new ServiceTaskExecutionException("A runtime tenant is required for this context source.");

	private ContextEnrichmentConfiguration ParseConfiguration(IDictionary<string, string> attributes)
	{
		return new ContextEnrichmentConfiguration
		{
			SourceType = attributes.GetValueOrDefault("context:sourceType", "api"),
			EnrichmentType = attributes.GetValueOrDefault("context:type", "general"),
			DataType = attributes.GetValueOrDefault("context:dataType", "general"),
			SourceUrl = attributes.GetValueOrDefault("context:sourceUrl", ""),
			SourceQuery = attributes.GetValueOrDefault("context:query", ""),
			HttpMethod = attributes.GetValueOrDefault("context:httpMethod", "GET"),
			Headers = ParseHeaders(attributes.GetValueOrDefault("context:headers", "")),
			Authentication = ParseAuthentication(attributes),
			Timeout = int.TryParse(attributes.GetValueOrDefault("context:timeout", "30"), out var timeout) ? timeout : 30,
			ResultVariable = attributes.GetValueOrDefault("context:resultVariable", "enrichedContext"),
			MergeStrategy = attributes.GetValueOrDefault("context:mergeStrategy", "replace"),
			FilterExpression = attributes.GetValueOrDefault("context:filter", ""),
			TransformExpression = attributes.GetValueOrDefault("context:transform", ""),
			InputVariables = attributes.GetValueOrDefault("context:inputVariables", "").Split(',', StringSplitOptions.RemoveEmptyEntries),
			CacheKey = attributes.GetValueOrDefault("context:cacheKey", ""),
			CacheTtl = int.TryParse(attributes.GetValueOrDefault("context:cacheTtl", "0"), out var ttl) ? ttl : 0,
			RetryCount = int.TryParse(attributes.GetValueOrDefault("context:retryCount", "3"), out var retries) ? retries : 3,
			FailOnError = string.Equals(attributes.GetValueOrDefault("context:failOnError", "true"), "true", StringComparison.OrdinalIgnoreCase)
		};
	}

	private AuthenticationConfig? ParseAuthentication(IDictionary<string, string> attributes)
	{
		var authType = attributes.GetValueOrDefault("context:authType", "");
		if (string.IsNullOrEmpty(authType))
		{
			return null;
		}

		return authType.ToLowerInvariant() switch
		{
			"bearer" => new AuthenticationConfig
			{
				Type = "Bearer",
				Token = attributes.GetValueOrDefault("context:authToken", "")
			},
			"basic" => new AuthenticationConfig
			{
				Type = "Basic",
				Username = attributes.GetValueOrDefault("context:authUsername", ""),
				Password = attributes.GetValueOrDefault("context:authPassword", "")
			},
			"apikey" => new AuthenticationConfig
			{
				Type = "ApiKey",
				ApiKey = attributes.GetValueOrDefault("context:authApiKey", ""),
				ApiKeyHeader = attributes.GetValueOrDefault("context:authApiKeyHeader", "X-API-Key")
			},
			_ => null
		};
	}

	private async Task<Dictionary<string, object>> ReadRestAsync(ContextEnrichmentConfiguration config, IDictionary<string, object> variables, CancellationToken ct)
	{
		var url = BuildUrlWithParameters(config.SourceUrl, config.InputVariables, variables);
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
		deadline.CancelAfter(TimeSpan.FromSeconds(config.Timeout));
		try
		{
			var attempt = 0;
			while (true)
			{
				using var request = BuildRestRequest(config, url, variables);
				try
				{
					using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
					if (!IsRetryableStatusCode(response.StatusCode) || attempt >= config.RetryCount)
					{
						if (!response.IsSuccessStatusCode)
						{
							throw new ServiceTaskExecutionException($"Context source returned HTTP {(int)response.StatusCode}.");
						}
						await response.Content.LoadIntoBufferAsync(MaxSourceBytes, deadline.Token);
						return ParseContent(await response.Content.ReadAsStringAsync(deadline.Token));
					}
				}
				catch (HttpRequestException ex) when (attempt < config.RetryCount && ex.HttpRequestError != HttpRequestError.ConfigurationLimitExceeded)
				{
					// A fresh request, including its body, is constructed for every attempt.
				}
				attempt++;
				await Task.Delay(TimeSpan.FromSeconds(1 << Math.Min(attempt, 5)), deadline.Token);
			}
		}
		catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
		{
			throw new ServiceTaskExecutionException("Context source timed out.", ex);
		}
	}

	private static HttpRequestMessage BuildRestRequest(ContextEnrichmentConfiguration config, string url, IDictionary<string, object> variables)
	{
		var request = new HttpRequestMessage(new HttpMethod(config.HttpMethod), url);

		// Add headers
		foreach (var (key, value) in config.Headers)
		{
			request.Headers.TryAddWithoutValidation(key, value);
		}

		// Add authentication
		if (config.Authentication != null)
		{
			ApplyAuthentication(request, config.Authentication);
		}

		// Add request body for POST/PUT
		if ((string.Equals(config.HttpMethod, "POST", StringComparison.InvariantCultureIgnoreCase) || string.Equals(config.HttpMethod, "PUT", StringComparison.InvariantCultureIgnoreCase))
			&& !string.IsNullOrEmpty(config.SourceQuery))
		{
			var requestBody = BuildRequestBody(config.SourceQuery, variables);
			request.Content = new StringContent(requestBody, Encoding.UTF8, "application/json");
		}

		return request;
	}

	private async Task<Dictionary<string, object>> ReadDatabaseAsync(string tenant, ContextEnrichmentConfiguration config,
		IDictionary<string, object> variables, CancellationToken ct)
	{
		await using var scope = (_scopes ?? throw new ServiceTaskExecutionException("Database context source is unavailable.")).CreateAsyncScope();
		var query = BuildRequestBody(config.SourceQuery, variables);
		var data = await scope.ServiceProvider.GetRequiredService<IContextEnrichmentReader>().ReadAsync(tenant, query, ct)
			?? throw new ServiceTaskExecutionException("Context record was not found.");
		if (config.CacheTtl > 0 && !string.IsNullOrWhiteSpace(config.CacheKey))
		{
			scope.ServiceProvider.GetRequiredService<ContextEnrichmentCache>().Write(tenant, config.CacheKey, data, config.CacheTtl);
		}
		return data;
	}

	private Dictionary<string, object> ReadCache(string tenant, string key)
	{
		using var scope = (_scopes ?? throw new ServiceTaskExecutionException("Context cache is unavailable.")).CreateScope();
		return scope.ServiceProvider.GetRequiredService<ContextEnrichmentCache>().Read(tenant, key)
			?? throw new ServiceTaskExecutionException("Context cache entry was not found.");
	}

	private async Task<Dictionary<string, object>> ReadCompositeAsync(string tenant, ContextEnrichmentConfiguration config, IDictionary<string, object> variables, CancellationToken ct)
	{
		var data = new Dictionary<string, object>(StringComparer.Ordinal);
		var errors = new Dictionary<string, string>(StringComparer.Ordinal);
		async Task AddAsync(string name, Func<Task<Dictionary<string, object>>> read)
		{
			try
			{
				data[name] = await read();
			}
			catch (Exception ex) when (!config.FailOnError && ex is not OperationCanceledException)
			{
				errors[name] = ex.Message;
			}
		}
		if (!string.IsNullOrWhiteSpace(config.SourceQuery))
		{
			await AddAsync("database", () => ReadDatabaseAsync(tenant, config with { CacheTtl = 0 }, variables, ct));
		}
		if (!string.IsNullOrWhiteSpace(config.CacheKey))
		{
			await AddAsync("cache", () => Task.FromResult(ReadCache(tenant, config.CacheKey)));
		}
		if (!string.IsNullOrWhiteSpace(config.SourceUrl))
		{
			await AddAsync("api", () => ReadRestAsync(config, variables, ct));
		}
		if (errors.Count > 0)
		{
			data["errors"] = errors;
		}
		return data.Count > 0 ? data : throw new ServiceTaskExecutionException("Composite context requires at least one configured source.");
	}

	private static async Task<Dictionary<string, object>> ReadFileAsync(string path, CancellationToken ct)
	{
		await using var stream = File.OpenRead(path);
		using var content = new StreamContent(stream);
		await content.LoadIntoBufferAsync(MaxSourceBytes, ct);
		var text = await content.ReadAsStringAsync(ct);
		var data = path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
			? JsonSerializer.Deserialize<Dictionary<string, object>>(text, JsonOptions) ?? throw new JsonException("Expected a context object.")
			: new Dictionary<string, object>(StringComparer.Ordinal) { ["fileContent"] = text };
		data["filePath"] = path;
		data["enrichmentSource"] = "filesystem";
		data["enrichedAt"] = DateTime.UtcNow;
		return data;
	}

	private static Dictionary<string, object> ParseContent(string content)
	{
		try
		{
			return JsonSerializer.Deserialize<Dictionary<string, object>>(content, JsonOptions) ?? new(StringComparer.Ordinal);
		}
		catch (JsonException)
		{
			return new(StringComparer.Ordinal) { ["rawResponse"] = content };
		}
	}

	private static object Transform(Dictionary<string, object> data, ContextEnrichmentConfiguration config)
	{
		object selected = data;
		if (!string.IsNullOrWhiteSpace(config.FilterExpression))
		{
			var path = config.FilterExpression.Split('.');
			if (path[0] != "$")
			{
				throw new ServiceTaskExecutionException("Use $.property paths for context:filter.");
			}
			var value = JsonSerializer.SerializeToElement(data);
			foreach (var name in path.Skip(1))
			{
				if (name.Length == 0 || value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out value))
				{
					throw new ServiceTaskExecutionException("Context filter selected no value.");
				}
			}
			selected = value;
		}
		if (string.IsNullOrWhiteSpace(config.TransformExpression))
		{
			return selected;
		}
		return FeelEvaluator.EvaluateExpression(config.TransformExpression,
			new Dictionary<string, object>(StringComparer.Ordinal) { ["data"] = selected })
			?? throw new ServiceTaskExecutionException("Context transformation produced no value.");
	}

	private static void MergeEnrichedData(object data, ContextEnrichmentConfiguration config, IDictionary<string, object> variables)
	{
		var strategy = config.MergeStrategy.ToLowerInvariant();
		if (strategy == "replace")
		{
			variables[config.ResultVariable] = data;
			return;
		}
		var fields = AsDictionary(data) ?? throw new ServiceTaskExecutionException("Merging or flattening a context requires an object.");
		if (strategy == "flatten")
		{
			foreach (var (key, value) in fields)
			{
				variables["context_" + key] = value;
			}
			return;
		}
		if (strategy != "merge")
		{
			throw new ServiceTaskExecutionException("Unknown context merge strategy.");
		}
		var merged = variables.TryGetValue(config.ResultVariable, out var existing) ? AsDictionary(existing) : null;
		merged = merged is null ? new(StringComparer.Ordinal) : new(merged, StringComparer.Ordinal);
		foreach (var (key, value) in fields)
		{
			merged[key] = value;
		}
		variables[config.ResultVariable] = merged;
	}

	private static Dictionary<string, object>? AsDictionary(object? value) => value switch
	{
		Dictionary<string, object> result => result,
		JsonElement { ValueKind: JsonValueKind.Object } json => json.Deserialize<Dictionary<string, object>>(JsonOptions),
		_ => null
	};

	private static Dictionary<string, string> ParseHeaders(string headersString)
	{
		var headers = new Dictionary<string, string>(StringComparer.Ordinal);
		if (string.IsNullOrEmpty(headersString))
		{
			return headers;
		}

		var headerPairs = headersString.Split(';', StringSplitOptions.RemoveEmptyEntries);
		foreach (var pair in headerPairs)
		{
			var keyValue = pair.Split(':', 2, StringSplitOptions.RemoveEmptyEntries);
			if (keyValue.Length == 2)
			{
				headers[keyValue[0].Trim()] = keyValue[1].Trim();
			}
		}

		return headers;
	}

	private static void ApplyAuthentication(HttpRequestMessage request, AuthenticationConfig auth)
	{
		switch (auth.Type)
		{
			case "Bearer":
				request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", auth.Token);
				break;
			case "Basic":
				var basicAuth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{auth.Username}:{auth.Password}"));
				request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", basicAuth);
				break;
			case "ApiKey":
				request.Headers.TryAddWithoutValidation(auth.ApiKeyHeader, auth.ApiKey);
				break;
		}
	}

	private static string BuildUrlWithParameters(string baseUrl, string[] inputVariables, IDictionary<string, object> variables)
	{
		if (inputVariables.Length == 0)
		{
			return baseUrl;
		}

		var uriBuilder = new UriBuilder(baseUrl);
		var queryBuilder = new StringBuilder(uriBuilder.Query.TrimStart('?'));

		foreach (var varName in inputVariables)
		{
			if (variables.TryGetValue(varName.Trim(), out var value))
			{
				if (queryBuilder.Length > 0)
				{
					queryBuilder.Append('&');
				}

				queryBuilder.Append($"{varName}={Uri.EscapeDataString(value?.ToString() ?? "")}");
			}
		}

		uriBuilder.Query = queryBuilder.ToString();
		return uriBuilder.ToString();
	}

	private static string BuildRequestBody(string template, IDictionary<string, object> variables)
	{
		if (!template.Contains('{', StringComparison.Ordinal))
		{
			return template;
		}
		var body = template;
		foreach (var (key, value) in variables)
		{
			body = body.Replace($"{{{key}}}", value?.ToString() ?? "", StringComparison.Ordinal);
		}
		return body;
	}

	private static bool IsRetryableStatusCode(System.Net.HttpStatusCode statusCode)
	{
		return statusCode switch
		{
			System.Net.HttpStatusCode.RequestTimeout or
			System.Net.HttpStatusCode.TooManyRequests or
			System.Net.HttpStatusCode.InternalServerError or
			System.Net.HttpStatusCode.BadGateway or
			System.Net.HttpStatusCode.ServiceUnavailable or
			System.Net.HttpStatusCode.GatewayTimeout => true,
			_ => false
		};
	}

	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		WriteIndented = false,
		DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
	};

	#region Configuration Models

	private sealed record ContextEnrichmentConfiguration
	{
		public string SourceType { get; init; } = "api";
		public string EnrichmentType { get; init; } = "general";
		public string DataType { get; init; } = "general";
		public string SourceUrl { get; init; } = "";
		public string SourceQuery { get; init; } = "";
		public string HttpMethod { get; init; } = "GET";
		public Dictionary<string, string> Headers { get; init; } = new(StringComparer.Ordinal);
		public AuthenticationConfig? Authentication { get; init; }
		public int Timeout { get; init; } = 30;
		public string ResultVariable { get; init; } = "enrichedContext";
		public string MergeStrategy { get; init; } = "replace";
		public string FilterExpression { get; init; } = "";
		public string TransformExpression { get; init; } = "";
		public string[] InputVariables { get; init; } = [];
		public string CacheKey { get; init; } = "";
		public int CacheTtl { get; init; }
		public int RetryCount { get; init; } = 3;
		public bool FailOnError { get; init; } = true;
	}

	private sealed record AuthenticationConfig
	{
		public string Type { get; init; } = "";
		public string Token { get; init; } = "";
		public string Username { get; init; } = "";
		public string Password { get; init; } = "";
		public string ApiKey { get; init; } = "";
		public string ApiKeyHeader { get; init; } = "X-API-Key";
	}

	#endregion Configuration Models
}
