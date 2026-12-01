using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Domain.Model.Bpmn;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Engine.Modeling;

public sealed partial class ProcessModelDraftService(BpmnDbContext database, ProcessDraftGenerator generator, ProcessModelValidator validator,
	ModelingXmlLimits limits, IRepositoryService repository, DraftAuditDelivery audit, IOptions<ModelingOptions> options, TimeProvider clock)
{
	public async Task<ProcessModelDraft> CreateAsync(ClaimsPrincipal caller, string description, CancellationToken token)
	{
		var actor = await ModelingIdentity.ManageAsync(caller, database, token);
		if (string.IsNullOrWhiteSpace(description) || description.Length > options.Value.MaxDescriptionLength)
		{
			throw new ModelingRequestException(400, "MODEL-DESCRIPTION", "Eine Beschreibung innerhalb des Zeichenlimits eingeben.");
		}
		await GenerationQuotaStore.ReserveAsync(database, actor.TenantId, options.Value.GenerationsPerHour, clock, token);
		var generated = await generator.GenerateAsync(description, token);
		var draft = new ProcessModelDraft
		{
			Id = Guid.NewGuid(),
			TenantId = actor.TenantId,
			CreatedBy = actor.Subject,
			Revision = 1,
			State = ProcessModelDraftState.Draft,
			Xml = generated.Xml,
			DiagnosticsJson = JsonSerializer.Serialize(generated.Diagnostics),
			ModelVersion = generated.ModelVersion,
			PromptVersion = generated.PromptVersion,
			RepairAttempts = generated.RepairAttempts,
			PromptHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(description))),
			PromptLength = description.Length
		};
		database.ProcessModelDrafts.Add(draft);
		var record = DraftAuditDelivery.Enqueue(database, draft, actor, "modeling.create", clock);
		await database.SaveChangesAsync(token);
		database.Entry(draft).State = EntityState.Detached;
		database.Entry(record).State = EntityState.Detached;
		await audit.DeliverAsync(record.Id, token);
		return draft;
	}

	public async Task<ProcessModelDraft> GetAsync(ClaimsPrincipal caller, Guid id, CancellationToken token)
	{
		var actor = await ModelingIdentity.ReadAsync(caller, database, token);
		return await database.ProcessModelDrafts.AsNoTracking().SingleOrDefaultAsync(d => d.TenantId == actor.TenantId && d.Id == id, token)
			?? throw NotFound();
	}

	public async Task<IReadOnlyList<ValidationDiagnostic>> ValidateAsync(ClaimsPrincipal caller, Guid id, CancellationToken token)
	{
		var draft = await GetAsync(caller, id, token);
		return await DraftModelValidation.ValidateAsync(draft, limits, validator, token);
	}

	public Task<ProcessModelDraft> RequestApprovalAsync(ClaimsPrincipal caller, Guid id, int revision, CancellationToken token) =>
		TransitionAsync(caller, id, revision, ProcessModelDraftState.Validated, token);

	public Task<ProcessModelDraft> ApproveAsync(ClaimsPrincipal caller, Guid id, int revision, CancellationToken token) =>
		TransitionAsync(caller, id, revision, ProcessModelDraftState.Approved, token);

	public Task<ProcessModelDraft> RejectAsync(ClaimsPrincipal caller, Guid id, int revision, CancellationToken token) =>
		TransitionAsync(caller, id, revision, ProcessModelDraftState.Rejected, token);

	public Task<ProcessModelDraft> DeployAsync(ClaimsPrincipal caller, Guid id, int revision, CancellationToken token) =>
		TransitionAsync(caller, id, revision, ProcessModelDraftState.Deployed, token);

	private async Task<ProcessModelDraft> TransitionAsync(ClaimsPrincipal caller, Guid id, int revision, ProcessModelDraftState next, CancellationToken token)
	{
		var actor = await ModelingIdentity.ManageAsync(caller, database, token);
		await using var transaction = await database.Database.BeginTransactionAsync(token);
		var draft = await database.ProcessModelDrafts.SingleOrDefaultAsync(d => d.Id == id && d.TenantId == actor.TenantId, token) ?? throw NotFound();
		if (next == ProcessModelDraftState.Deployed && draft.State == next && draft.Revision == (long)revision + 1)
		{
			database.Entry(draft).State = EntityState.Detached;
			return draft;
		}
		CheckRevision(draft, revision);
		var action = (draft.State, next) switch
		{
			(ProcessModelDraftState.Draft, ProcessModelDraftState.Validated) => "modeling.request-approval",
			(ProcessModelDraftState.Validated, ProcessModelDraftState.Approved) => "modeling.approve",
			(ProcessModelDraftState.Draft or ProcessModelDraftState.Validated, ProcessModelDraftState.Rejected) => "modeling.reject",
			(ProcessModelDraftState.Approved, ProcessModelDraftState.Deployed) => "modeling.deploy",
			_ => throw new ModelingRequestException(409, "MODEL-STATE", "Die Aktion ist im aktuellen Entwurfszustand gesperrt.")
		};
		if (next != ProcessModelDraftState.Rejected)
		{
			var diagnostics = await DraftModelValidation.ValidateAsync(draft, limits, validator, token);
			if (draft.Xml is null || diagnostics.Any(d => d.Severity >= ValidationSeverity.Error))
			{
				throw new ModelingRequestException(409, "MODEL-BLOCKING-DIAGNOSTICS", "Die Diagnosen des Entwurfs müssen zuerst behoben werden.");
			}
		}
		if (next == ProcessModelDraftState.Approved)
		{
			CheckApprover(draft, actor.Subject);
			draft.ApprovedBy = actor.Subject;
		}
		if (next == ProcessModelDraftState.Deployed)
		{
			CheckApprover(draft, draft.ApprovedBy);
			var definition = await repository.DeployAsync(draft.Xml!, $"KI-Entwurf {draft.Id:D}", actor.TenantId, token);
			draft.DeployedDefinitionId = definition.Id;
		}
		draft.State = next;
		draft.Revision++;
		var record = DraftAuditDelivery.Enqueue(database, draft, actor, action, clock);
		await SaveRevisionAsync(token);
		await transaction.CommitAsync(token);
		database.Entry(draft).State = EntityState.Detached;
		database.Entry(record).State = EntityState.Detached;
		await audit.DeliverAsync(record.Id, token);
		return draft;
	}

	private void CheckApprover(ProcessModelDraft draft, string? approver)
	{
		if (string.IsNullOrWhiteSpace(approver) || (options.Value.RequireSeparateApprover && string.Equals(draft.CreatedBy, approver, StringComparison.Ordinal)))
		{
			throw new ModelingRequestException(403, "MODEL-APPROVER", "Eine unabhängige Freigabe ist erforderlich.");
		}
	}

	private static void CheckRevision(ProcessModelDraft draft, int revision)
	{
		if (draft.Revision != revision)
		{
			throw RevisionConflict();
		}
	}

	private async Task SaveRevisionAsync(CancellationToken token)
	{
		try
		{
			await database.SaveChangesAsync(token);
		}
		catch (DbUpdateConcurrencyException)
		{
			throw RevisionConflict();
		}
	}

	private static ModelingRequestException RevisionConflict() => new(409, "MODEL-REVISION", "Der Entwurf wurde inzwischen geändert.");
	private static ModelingRequestException NotFound() => new(404, "MODEL-NOT-FOUND", "Der Entwurf wurde nicht gefunden.");
}
