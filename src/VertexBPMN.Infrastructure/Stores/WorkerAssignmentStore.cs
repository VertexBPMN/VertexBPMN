using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Infrastructure.Stores;

internal sealed class WorkerAssignmentStore(BpmnDbContext db) : IWorkerAssignmentStore
{
    private const int BatchSize = 64;

    public async Task<List<WorkerNode>> ListWorkersAsync(CancellationToken cancellationToken)
        => (await db.WorkerRegistrations.AsNoTracking().OrderBy(worker => worker.Id).ToListAsync(cancellationToken))
            .ConvertAll(worker => worker.ToWorkerNode());

    public async Task<WorkerNode?> FindWorkerAsync(string id, CancellationToken cancellationToken)
        => (await db.WorkerRegistrations.AsNoTracking().SingleOrDefaultAsync(worker => worker.Id == id, cancellationToken))?.ToWorkerNode();

    public async Task<bool> UpdateHeartbeatAsync(string id, int currentLoad, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        return await db.WorkerRegistrations.Where(worker => worker.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(worker => worker.LastHeartbeat, now)
                .SetProperty(worker => worker.CurrentLoad, currentLoad)
                .SetProperty(worker => worker.Revision, worker => worker.Revision + 1), cancellationToken) == 1;
    }

    public async Task<int> RebalanceAsync(LoadBalancingConfig configuration, CancellationToken cancellationToken)
    {
        Guid? after = null;
        var assigned = 0;
        var started = DateTime.UtcNow;
        while (true)
        {
            var cutoff = DateTime.UtcNow - configuration.WorkerTimeout;
            var eligible = MovableTokens(cutoff).Where(token => token.CreatedAt <= started);
            if (after is { } cursor)
            {
                eligible = eligible.Where(token => token.Id.CompareTo(cursor) > 0);
            }
            var page = await eligible.OrderBy(token => token.Id).Take(BatchSize)
                .Select(token => new Candidate(token.Id, token.NodeType, token.AssignedWorker, token.Revision))
                .ToListAsync(cancellationToken);
            if (page.Count == 0)
            {
                return assigned;
            }
            var workers = await AvailableWorkersAsync(cutoff, cancellationToken);
            if (workers.Count == 0)
            {
                return assigned;
            }
            foreach (var token in page)
            {
                var available = workers.Where(worker => worker.Available > 0 && worker.Supports(token.NodeType)).ToList();
                if (available.Count == 0)
                {
                    continue;
                }
                var worker = SelectWorker(available, configuration.Strategy, assigned);
                try
                {
                    if (await TryAssignAsync(token, worker, configuration.WorkerTimeout, cancellationToken) is not null)
                    {
                        worker.Available--;
                        worker.Registration.Revision++;
                        assigned++;
                    }
                }
                catch (System.Data.Common.DbException error) when (IsWriteContention(error))
                {
                    // Another writer won. This attempt committed no assignment and a later pass can retry.
                }
            }
            if (page.Count < BatchSize)
            {
                return assigned;
            }
            after = page[^1].Id;
        }
    }

    public async Task AssignNewTokenAsync(ExecutionToken token, CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromMinutes(2);
        var active = await AvailableWorkersAsync(DateTime.UtcNow - timeout, cancellationToken);
        var available = active.FindAll(worker => worker.Supports(token.NodeType));
        if (available.Count == 0)
        {
            return;
        }
        var worker = SelectWorker(available, LoadBalancingStrategy.LeastLoaded, 0);
        var candidate = new Candidate(token.Id, token.NodeType, token.AssignedWorker, token.Revision);
        if (await TryAssignAsync(candidate, worker, timeout, cancellationToken) is { } assignedAt)
        {
            token.AssignedWorker = worker.Registration.Id;
            token.AssignedAt = assignedAt;
            token.Revision++;
        }
    }

    private IQueryable<ExecutionToken> MovableTokens(DateTime cutoff)
        => db.ExecutionTokens.Where(token => token.State == ExecutionToken.PendingState
            && token.ActivityExecutionId == null && token.ScopeExecutionId == null
            && (token.AssignedWorker == null || ((token.AssignedAt == null || token.AssignedAt < cutoff)
                && !db.WorkerRegistrations.Any(owner => owner.Id == token.AssignedWorker && owner.LastHeartbeat >= cutoff)))
            && !db.ExternalTaskJobs.Any(job => job.WaitTokenId == token.Id));

    private Task<List<WorkerCapacity>> AvailableWorkersAsync(DateTime cutoff, CancellationToken cancellationToken)
        => (from worker in db.WorkerRegistrations.AsNoTracking()
            where worker.LastHeartbeat >= cutoff && worker.CurrentLoad < worker.MaxCapacity
            let pending = db.ExecutionTokens.Count(token => token.AssignedWorker == worker.Id && token.State == ExecutionToken.PendingState)
            where pending < worker.MaxCapacity - worker.CurrentLoad
            orderby worker.Id
            select new WorkerCapacity(worker, worker.MaxCapacity - worker.CurrentLoad - pending)).ToListAsync(cancellationToken);

    private async Task<DateTime?> TryAssignAsync(Candidate token, WorkerCapacity worker, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var cutoff = now - timeout;
        var expectedRevision = worker.Registration.Revision;
        var workerId = worker.Registration.Id;
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        // Serialize reservations on this worker with competing hosts and heartbeat/capability updates.
        var capacityHeld = await db.WorkerRegistrations.Where(candidate => candidate.Id == workerId
                && candidate.Revision == expectedRevision && candidate.LastHeartbeat >= cutoff
                && db.ExecutionTokens.Count(job => job.AssignedWorker == workerId && job.State == ExecutionToken.PendingState)
                    < candidate.MaxCapacity - candidate.CurrentLoad)
            .ExecuteUpdateAsync(update => update.SetProperty(candidate => candidate.Revision, candidate => candidate.Revision + 1), cancellationToken);
        if (capacityHeld == 0)
        {
            return null;
        }
        var changed = await MovableTokens(cutoff).Where(candidate => candidate.Id == token.Id && candidate.Revision == token.Revision
                && candidate.AssignedWorker == token.Owner && candidate.NodeType == token.NodeType)
            .ExecuteUpdateAsync(update => update.SetProperty(candidate => candidate.AssignedWorker, workerId)
                .SetProperty(candidate => candidate.AssignedAt, now)
                .SetProperty(candidate => candidate.Revision, candidate => candidate.Revision + 1), cancellationToken);
        if (changed == 0)
        {
            return null;
        }
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }
        return now;
    }

    private static WorkerCapacity SelectWorker(List<WorkerCapacity> choices, LoadBalancingStrategy strategy, int assigned)
        => strategy switch
        {
            LoadBalancingStrategy.RoundRobin => choices[assigned % choices.Count],
            LoadBalancingStrategy.Random => choices[System.Security.Cryptography.RandomNumberGenerator.GetInt32(choices.Count)],
            LoadBalancingStrategy.WeightedRoundRobin => choices.MinBy(worker => (worker.Registration.MaxCapacity - worker.Available + 1d) / worker.Registration.MaxCapacity)!,
            _ => choices.MinBy(worker => worker.Registration.MaxCapacity - worker.Available)!
        };

    private static bool IsWriteContention(System.Data.Common.DbException error) => error switch
    {
        Npgsql.PostgresException postgres => postgres.SqlState is "40001" or "40P01",
        Microsoft.Data.Sqlite.SqliteException sqlite => sqlite.SqliteErrorCode is 5 or 6,
        Microsoft.Data.SqlClient.SqlException sql => sql.Number is 1205 or 3960,
        _ => false
    };

    private sealed record Candidate(Guid Id, string NodeType, string? Owner, long Revision);
    private sealed class WorkerCapacity(WorkerRegistration registration, int available)
    {
        public WorkerRegistration Registration { get; } = registration;
        public int Available { get; set; } = available;

        public bool Supports(string type) => Registration.SupportedNodeTypes.Contains(type, StringComparer.OrdinalIgnoreCase)
            || (type == "businessRuleTask" && Registration.SupportedNodeTypes.Contains("dmn", StringComparer.OrdinalIgnoreCase))
            || (type is "humanTask" or "caseTask" && Registration.SupportedNodeTypes.Contains("cmmn", StringComparer.OrdinalIgnoreCase));
    }
}
