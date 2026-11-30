using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Domain.Interfaces.Repositories;
using VertexBPMN.Domain.Model.Cmn;
using VertexBPMN.Domain.Model.Dmn;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Infrastructure.Stores;

public sealed class ProductionProcessInstanceStore : IProcessInstanceStore, IDistributedTokenExecutionStore
{
    private readonly BpmnDbContext _db;
    private readonly IDecisionRepository? _decisions;
    private readonly ICaseExecutionRuntime? _cases;
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public ProductionProcessInstanceStore(BpmnDbContext db) => _db = db;

    public ProductionProcessInstanceStore(BpmnDbContext db, IDecisionRepository decisions, ICaseExecutionRuntime cases) : this(db)
    {
        _decisions = decisions;
        _cases = cases;
    }

    // BPMN
    public async Task SaveBpmnModelAsync(string processId, string bpmnXml)
    {
        var currentVersion = await GlobalDefinitions(processId)
            .Select(p => (int?)p.Version).FirstOrDefaultAsync() ?? 0;
        _db.ProcessDefinitions.Add(new ProcessDefinition
        {
            Id = Guid.NewGuid(),
            Key = processId,
            Name = processId,
            Version = checked(currentVersion + 1),
            Deployment = new EngineDeployment { Id = Guid.NewGuid(), Name = processId, CreatedAt = DateTime.UtcNow },
            BpmnXml = bpmnXml,
            CreatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();
    }

    public async Task<string> GetBpmnModelAsync(string processId)
        => (await GlobalDefinitions(processId).AsNoTracking().FirstOrDefaultAsync())
            ?.BpmnXml ?? throw new InvalidOperationException($"Process {processId} not found.");

    public async Task<IEnumerable<string>> ListProcessesAsync()
        => await _db.ProcessDefinitions.AsNoTracking()
            .Where(p => p.TenantId == null)
            .Select(p => p.Key)
            .Distinct()
            .ToListAsync();

    private IOrderedQueryable<ProcessDefinition> GlobalDefinitions(string processId) =>
        _db.ProcessDefinitions.Where(p => p.Key == processId && p.TenantId == null)
            .OrderByDescending(p => p.Version);

    // Instances
    public async Task StartProcessInstanceAsync(ProcessInstance instance, string deploymentKey, string? deployedXml, CancellationToken cancellationToken = default)
    {
        instance.ProcessDefinitionId = await GlobalDefinitions(deploymentKey)
            .Where(p => deployedXml == null || p.BpmnXml == deployedXml)
            .Select(p => (Guid?)p.Id).FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"Process definition '{deploymentKey}' has not been deployed.");
        _db.ProcessInstances.Add(instance);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveInstanceAsync(ProcessInstance instance)
    {
        var tracked = await _db.ProcessInstances.FindAsync(instance.Id);
        if (tracked == null)
		{
			_db.ProcessInstances.Add(instance);
		}
		else
        {
            tracked.State = instance.State;
            tracked.EndedAt = instance.EndedAt;
            tracked.Status = instance.Status;
        }
        await _db.SaveChangesAsync();
    }

    public async Task<ProcessInstance> GetInstanceAsync(string instanceId)
    {
        var guid = Guid.Parse(instanceId);
        return await _db.ProcessInstances.AsNoTracking()
                   .FirstOrDefaultAsync(p => p.Id == guid)
               ?? throw new InvalidOperationException($"Instance {instanceId} not found.");
    }

    // Tokens
    public async Task SaveTokenAsync(ExecutionToken token)
    {
        ArgumentNullException.ThrowIfNull(token);

        if (token.Id == Guid.Empty)
        {
            throw new ArgumentException(
                "Execution token must have a non-empty Id.",
                nameof(token));
        }

        if (string.IsNullOrWhiteSpace(token.State))
        {
            token.SetState(ExecutionToken.PendingState);
        }
        var existing = await _db.ExecutionTokens.FindAsync(token.Id);
        if (existing == null)
        {
            _db.ExecutionTokens.Add(token);
        }
        else
        {
            if (existing.ProcessInstanceId != token.ProcessInstanceId)
            {
                throw new InvalidOperationException("An execution token cannot move between process instances.");
            }
            existing.CurrentNodeId = token.CurrentNodeId;
            existing.NodeType = token.NodeType;
            existing.Variables = new(token.Variables, StringComparer.Ordinal);
            existing.State = token.State;
            existing.AssignedWorker = token.AssignedWorker;
            existing.AssignedAt = token.AssignedAt;
            existing.RetryCount = token.RetryCount;
            _db.Entry(existing).Property(candidate => candidate.Revision).OriginalValue = token.Revision;
            existing.Revision = checked(token.Revision + 1);
        }
        await _db.SaveChangesAsync();
        if (existing is not null)
        {
            token.Revision = existing.Revision;
        }
        _db.Entry(existing ?? token).State = EntityState.Detached;
    }

    public async Task<bool> TryExecuteTokenAsync(ExecutionToken token, Func<CancellationToken, Task> execute, CancellationToken cancellationToken)
    {
        // The claim, the successor token and the durable dispatch share a transaction. Rollback frees an interrupted claim.
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        var claimed = await _db.ExecutionTokens.Where(current => current.Id == token.Id && current.Revision == token.Revision
                && current.State == ExecutionToken.PendingState && current.CurrentNodeId == token.CurrentNodeId
                && current.AssignedWorker == token.AssignedWorker)
            .ExecuteUpdateAsync(update => update.SetProperty(current => current.Revision, current => current.Revision + 1), cancellationToken);
        if (claimed == 0)
        {
            return false;
        }
        token.Revision++;
        await execute(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task DistributeAsync(ExecutionToken token, Func<ExecutionToken, CancellationToken, Task> publish, CancellationToken cancellationToken)
    {
        await using var transaction = _db.Database.CurrentTransaction is null ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
        await SaveTokenAsync(token);
        await new WorkerAssignmentStore(_db).AssignNewTokenAsync(token, cancellationToken);
        await publish(token, cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
    }

    public async Task<ExecutionToken> GetTokenAsync(Guid tokenId)
        => await _db.ExecutionTokens.AsNoTracking()
               .FirstOrDefaultAsync(t => t.Id == tokenId)
           ?? throw new InvalidOperationException($"Token {tokenId} not found.");

    public async Task<List<ExecutionToken>> GetPendingTokensAsync()
        => await _db.ExecutionTokens.AsNoTracking()
            .Where(t => t.State == ExecutionToken.PendingState)
            .OrderBy(t => t.CreatedAt)
            .Take(500)
            .ToListAsync();

    public async Task<IReadOnlyList<ExecutionToken>> GetTokensForInstanceAsync(Guid processInstanceId, CancellationToken cancellationToken = default)
        => await _db.ExecutionTokens.AsNoTracking().Where(t => t.ProcessInstanceId == processInstanceId)
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).ToListAsync(cancellationToken);

    // Worker
    public async Task SaveWorkerAsync(WorkerNode worker)
    {
        var registration = await _db.WorkerRegistrations.FindAsync(worker.Id);
        if (registration is null)
        {
            registration = new WorkerRegistration { Id = worker.Id, RegisteredAt = DateTime.UtcNow };
            _db.WorkerRegistrations.Add(registration);
        }
        registration.HostName = worker.HostName;
        registration.Port = worker.Port;
        var capabilities = new HashSet<string>(worker.SupportedNodeTypes, StringComparer.OrdinalIgnoreCase);
        if (worker.SupportsDmn)
        {
            capabilities.Add("dmn");
        }
        if (worker.SupportsCmmn)
        {
            capabilities.Add("cmmn");
        }
        if (worker.SupportsBpmn)
        {
            capabilities.Add("bpmn");
        }
        registration.SupportedNodeTypes = [.. capabilities];
        registration.LastHeartbeat = worker.LastHeartbeat;
        registration.MaxCapacity = worker.MaxCapacity;
        registration.CurrentLoad = worker.CurrentLoad;
        registration.Revision++;
        await _db.SaveChangesAsync();
    }

    public async Task<WorkerNode?> GetWorkerAsync(string workerId)
        => (await _db.WorkerRegistrations.AsNoTracking().SingleOrDefaultAsync(worker => worker.Id == workerId))?.ToWorkerNode();

    public Task TouchWorkerAsync(string workerId)
    {
        var now = DateTime.UtcNow;
        return _db.WorkerRegistrations.Where(worker => worker.Id == workerId)
            .ExecuteUpdateAsync(update => update.SetProperty(worker => worker.LastHeartbeat, now)
                .SetProperty(worker => worker.Revision, worker => worker.Revision + 1));
    }

    public async Task<List<WorkerNode>> GetActiveWorkersAsync()
    {
        var cutoff = DateTime.UtcNow.AddMinutes(-2);
        return (await _db.WorkerRegistrations.AsNoTracking().Where(worker => worker.LastHeartbeat >= cutoff)
            .OrderBy(worker => worker.Id).ToListAsync()).ConvertAll(worker => worker.ToWorkerNode());
    }

    public Task RemoveWorkerAsync(string workerId)
        => _db.WorkerRegistrations.Where(worker => worker.Id == workerId).ExecuteDeleteAsync();

    // Dead Letter
    public Task SaveToDeadLetterQueueAsync<T>(T token, string errorMessage)
    {
        // Insert into DeadLetters table
        return Task.CompletedTask;
    }

    public async Task SaveDmnModelAsync(string decisionId, string dmnXml)
    {
        var decisions = _decisions ?? throw new InvalidOperationException("DMN registration requires a decision repository.");
        await decisions.UpsertDefinitionAsync(new DecisionDefinition(decisionId, decisionId, dmnXml, null));
        await decisions.SaveChangesAsync();
    }

    public async Task<string> GetDmnModelAsync(string decisionId, CancellationToken cancellationToken = default)
    {
        var decisions = _decisions ?? throw new InvalidOperationException("DMN lookup requires a decision repository.");
        return (await decisions.GetDefinitionAsync(decisionId, null, cancellationToken))?.DmnXml
            ?? throw new KeyNotFoundException($"DMN definition '{decisionId}' was not found.");
    }
    public Task SaveCaseTokenAsync(CaseToken token) => Task.CompletedTask;
    public Task<CaseToken> GetCaseTokenAsync(Guid tokenId) => Task.FromResult<CaseToken>(new CaseToken() { Id = tokenId });
    public Task<List<CaseToken>> GetPendingCaseTokensAsync() => Task.FromResult(new List<CaseToken>());
    public async Task SaveCmmnModelAsync(string caseId, string cmmnXml)
    {
        var cases = _cases ?? throw new InvalidOperationException("CMMN registration requires a case runtime.");
        await cases.DeployAsync(caseId, caseId, cmmnXml, "default");
    }

    public async Task<string> GetCmmnModelAsync(string caseId) =>
        (await _db.CaseDefinitions.AsNoTracking().Where(item => item.TenantId == "default" && item.Key == caseId)
            .Select(item => item.CmmnXml).SingleOrDefaultAsync())
        ?? throw new KeyNotFoundException($"CMMN definition '{caseId}' was not found.");
    public Task UpdateCaseModelAsync(CaseModel model) => Task.CompletedTask;
    public async Task SaveHistoricalCaseDataAsync(HistoricalCaseData data)
    {
        _db.CmmnHistory.Add(new CmmnHistoryRecord
        {
            Id = Guid.NewGuid(),
            CaseId = data.CaseId,
            CaseFileJson = JsonSerializer.Serialize(data.CaseFile, _json),
            CompletedPlanItemsJson = JsonSerializer.Serialize(data.CompletedPlanItems, _json),
            Timestamp = data.Timestamp
        });
        await _db.SaveChangesAsync();
    }

    public async Task<List<HistoricalCaseData>> GetHistoricalCaseDataAsync(string caseId)
    {
        var records = await _db.CmmnHistory.AsNoTracking()
            .Where(record => record.CaseId == caseId)
            .OrderBy(record => record.Timestamp)
            .ToListAsync();

        return records.Select(record => new HistoricalCaseData(
            record.CaseId,
            JsonSerializer.Deserialize<Dictionary<string, object>>(record.CaseFileJson, _json) ?? new(StringComparer.Ordinal),
            JsonSerializer.Deserialize<List<string>>(record.CompletedPlanItemsJson, _json) ?? new(),
            record.Timestamp)).ToList();
    }
}
