using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;

namespace VertexBPMN.Engine.Modeling;

public sealed partial class ProcessModelDraftService
{
	internal async Task<ProcessModelDraft> EditableAsync(ModelingIdentity actor, Guid id, int revision, CancellationToken token)
	{
		var draft = await database.ProcessModelDrafts.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id && d.TenantId == actor.TenantId, token) ?? throw NotFound();
		CheckRevision(draft, revision);
		if (draft.State != ProcessModelDraftState.Draft || draft.Xml is null)
		{
			throw new ModelingRequestException(409, "MODEL-EDIT-STATE", "Nur ein Entwurf mit Diagramm kann geändert werden.");
		}
		return draft;
	}

	internal async Task<ProcessModelDraft> SaveEditAsync(ModelingIdentity actor, ProcessModelDraft draft, ModelingXmlResult preview, CancellationToken token)
	{
		database.Attach(draft);
		draft.Xml = preview.Xml;
		draft.DiagnosticsJson = JsonSerializer.Serialize(preview.Diagnostics);
		draft.Revision++;
		var record = DraftAuditDelivery.Enqueue(database, draft, actor, "modeling.edit", clock);
		await SaveRevisionAsync(token);
		database.Entry(draft).State = EntityState.Detached;
		database.Entry(record).State = EntityState.Detached;
		await audit.DeliverAsync(record.Id, token);
		return draft;
	}
}
