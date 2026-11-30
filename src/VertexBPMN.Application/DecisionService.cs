using Microsoft.Extensions.Logging;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Domain.Interfaces.Repositories;
using VertexBPMN.Domain.Model.Dmn;


namespace VertexBPMN.Application;

/// <summary>
/// Persistent lifecycle for qualified DMN decision tables, literal expressions,
/// decision-requirements graphs and decision services.
/// </summary>
public class DecisionService : IDecisionService
{
	private readonly ILogger<DecisionService> _logger;
	private readonly IDecisionRepository _repository;
	private readonly DmnDecisionGraphCache _graphs;

	public DecisionService(ILogger<DecisionService> logger, IDecisionRepository repository)
		: this(logger, repository, new DmnDecisionGraphCache()) { }

	public DecisionService(ILogger<DecisionService> logger, IDecisionRepository repository, DmnDecisionGraphCache graphs)
	{
		_logger = logger ?? throw new ArgumentNullException(nameof(logger));
		_repository = repository ?? throw new ArgumentNullException(nameof(repository));
		_graphs = graphs ?? throw new ArgumentNullException(nameof(graphs));
	}

	public async IAsyncEnumerable<DecisionDefinition> ListAsync(string? key = null, string? tenantId = null,
		[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
	{
		await foreach (var def in _repository.ListDefinitionsAsync(key, tenantId, cancellationToken))
		{
			yield return def;
		}
	}

	public async IAsyncEnumerable<DecisionInstance> ListInstancesAsync(string? decisionKey = null, string? tenantId = null,
		[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
	{
		await foreach (var inst in _repository.ListInstancesAsync(decisionKey, tenantId, cancellationToken))
		{
			yield return inst;
		}
	}

	public async ValueTask<DecisionResult> EvaluateDecisionByKeyAsync(string decisionKey, IDictionary<string, object> variables,
		string? tenantId = null, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(decisionKey);
		ArgumentNullException.ThrowIfNull(variables);

		var evaluationId = Guid.NewGuid().ToString();
		var evaluationTime = DateTime.UtcNow;

		try
		{
			var definition = await _repository.GetDefinitionAsync(decisionKey, tenantId, cancellationToken);
			if (definition == null)
			{
				var msg = $"Decision definition '{decisionKey}' not found for tenant '{tenantId ?? "default"}'";
				_logger.LogWarning("Decision definition {DecisionKey} not found for tenant {TenantId}", decisionKey, tenantId ?? "default");
				await RecordInstanceAsync(new DecisionInstance(
					evaluationId, decisionKey, tenantId, evaluationTime,
					variables.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
					new Dictionary<string, object>(StringComparer.Ordinal), true, msg), cancellationToken);
				throw new KeyNotFoundException(msg);
			}

			var result = EvaluateDecisionTable(definition, variables);

			await RecordInstanceAsync(new DecisionInstance(
				evaluationId, decisionKey, tenantId, evaluationTime,
				variables.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
				result.Variables, false), cancellationToken);

			return result;
		}
		catch (Exception ex) when (ex is not KeyNotFoundException)
		{
			await RecordInstanceAsync(new DecisionInstance(
				evaluationId, decisionKey, tenantId, evaluationTime,
				variables.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
				new Dictionary<string, object>(StringComparer.Ordinal), true, ex.Message), cancellationToken);
			throw;
		}
	}

	public async ValueTask<DecisionDefinition?> GetDecisionByKeyAsync(string decisionKey, string? tenantId = null,
		CancellationToken cancellationToken = default)
		=> await _repository.GetDefinitionAsync(decisionKey, tenantId, cancellationToken);

	public async ValueTask DeployAsync(string decisionKey, string name, string dmnXml, string? tenantId = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(decisionKey);
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentException.ThrowIfNullOrWhiteSpace(dmnXml);

			if (_logger.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Debug))
			{
				_logger.LogDebug("Deploying decision {DecisionKey} for tenant {TenantId}", decisionKey, tenantId ?? "default");
			}

			_ = DmnDecisionGraph.Parse(dmnXml, decisionKey);
			var definition = new DecisionDefinition(decisionKey, name, dmnXml, tenantId);
			await _repository.UpsertDefinitionAsync(definition);
			await _repository.SaveChangesAsync();

			if (_logger.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Information))
			{
				_logger.LogInformation("Successfully deployed validated DMN decision graph {DecisionKey}", decisionKey);
			}
	}

	private async ValueTask RecordInstanceAsync(DecisionInstance instance, CancellationToken ct)
	{
		await _repository.AddInstanceAsync(instance, ct);
		await _repository.SaveChangesAsync(ct);
	}

	private DecisionResult EvaluateDecisionTable(DecisionDefinition definition, IDictionary<string, object> variables)
	{
		var result = _graphs.GetOrParse(definition.TenantId, definition.Key, definition.DmnXml).Evaluate(variables);
		return new DecisionResult(result);
	}

}
