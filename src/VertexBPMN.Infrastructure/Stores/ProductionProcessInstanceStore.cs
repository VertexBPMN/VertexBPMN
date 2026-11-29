using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Domain.Model.Cmn;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Infrastructure.Stores;

public sealed class ProductionProcessInstanceStore : IProcessInstanceStore
{
    private readonly BpmnDbContext _db;
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public ProductionProcessInstanceStore(BpmnDbContext db) => _db = db;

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
        }
        await _db.SaveChangesAsync();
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
    public Task SaveWorkerAsync(WorkerNode worker) => Task.CompletedTask; // TODO: Implement persistence (Upsert)
    public Task<WorkerNode?> GetWorkerAsync(string workerId)
    {
        // TODO: Replace with real retrieval from persistence layer once WorkerNodes are stored
        var worker = new WorkerNode(
            workerId,                // Id
            Environment.MachineName, // HostName
            0,                       // Port (unknown/default)
            DateTime.UtcNow,         // LastSeen
            new List<string>(),      // Capabilities
            0,                       // ActiveTasks
            1,                       // MaxTasks
            true,                    // IsActive
            false,                   // IsBusy
            true                     // IsHealthy
        );
        return Task.FromResult<WorkerNode?>(worker);
    }
    public Task<List<WorkerNode>> GetActiveWorkersAsync() => Task.FromResult(new List<WorkerNode>());
    public Task RemoveWorkerAsync(string workerId) => Task.CompletedTask;

    // Dead Letter
    public Task SaveToDeadLetterQueueAsync<T>(T token, string errorMessage)
    {
        // Insert into DeadLetters table
        return Task.CompletedTask;
    }

    // DMN / CMMN / Case � analog (separate Tabellen / Repos)
    public Task SaveDmnModelAsync(string decisionId, string dmnXml) => Task.CompletedTask;
    public Task<string> GetDmnModelAsync(string decisionId, CancellationToken cancellationToken = default) => Task.FromResult("");
    public Task SaveCaseTokenAsync(CaseToken token) => Task.CompletedTask;
    public Task<CaseToken> GetCaseTokenAsync(Guid tokenId) => Task.FromResult<CaseToken>(new CaseToken() { Id = tokenId });
    public Task<List<CaseToken>> GetPendingCaseTokensAsync() => Task.FromResult(new List<CaseToken>());
    public Task SaveCmmnModelAsync(string caseId, string cmmnXml) => Task.CompletedTask;
    public Task<string> GetCmmnModelAsync(string caseId) => Task.FromResult("");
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
