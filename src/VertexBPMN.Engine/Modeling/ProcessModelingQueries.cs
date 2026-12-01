using System.Security.Claims;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Application;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Engine.Modeling;

public sealed class ProcessModelingQueries(BpmnDbContext database, ProcessModelDraftService drafts,
	ProcessModelEditor editor, ProcessDiagramLayout layout, ModelingXmlLimits limits)
{
	public async Task<IReadOnlyList<ModelingDefinitionSummary>> ListDefinitionsAsync(ClaimsPrincipal caller, int offset, int limit, CancellationToken token)
	{
		var actor = await ModelingIdentity.ReadAsync(caller, database, token);
		if (offset < 0 || limit is < 1 or > 100)
		{
			throw new ModelingRequestException(400, "MODEL-PAGE", "Eine gültige Seitengröße von 1 bis 100 angeben.");
		}
		return await DefinitionsFor(actor.TenantId)
			.OrderBy(d => d.Key).ThenByDescending(d => d.Version).ThenBy(d => d.Id).Skip(offset).Take(limit)
			.Select(d => new ModelingDefinitionSummary(d.Id, d.Key, d.Name, d.Version)).ToArrayAsync(token);
	}

	public async Task<(ModelingDefinitionSummary Definition, string Xml)> GetDefinitionAsync(ClaimsPrincipal caller, Guid id, CancellationToken token)
	{
		var actor = await ModelingIdentity.ReadAsync(caller, database, token);
		var definition = await DefinitionsFor(actor.TenantId).Where(d => d.Id == id)
			.Select(d => new { Metadata = new ModelingDefinitionSummary(d.Id, d.Key, d.Name, d.Version), d.BpmnXml }).SingleOrDefaultAsync(token)
			?? throw new ModelingRequestException(404, "MODEL-DEFINITION", "Die Prozessdefinition wurde nicht gefunden.");
		return (definition.Metadata, ModelExportRedaction.Redact(definition.BpmnXml));
	}

	private IQueryable<ProcessDefinition> DefinitionsFor(string tenant)
	{
		var definitions = database.ProcessDefinitions.AsNoTracking();
		return database.Database.IsSqlServer()
			? definitions.Where(d => EF.Functions.Collate(d.TenantId!, "Latin1_General_100_BIN2") == tenant)
			: definitions.Where(d => d.TenantId == tenant);
	}

	public async Task<(ModelingXmlResult Result, ModelElementDiff Diff)> PreviewAsync(ClaimsPrincipal caller, Guid id,
		IReadOnlyList<ModelOperation?> operations, CancellationToken token)
	{
		var draft = await drafts.GetAsync(caller, id, token);
		return Preview(draft, operations, token);
	}

	internal (ModelingXmlResult Result, ModelElementDiff Diff) Preview(ProcessModelDraft draft, IReadOnlyList<ModelOperation?> operations, CancellationToken token)
	{
		if (draft.Xml is null)
		{
			throw new ModelingRequestException(409, "MODEL-NO-XML", "Für diesen Entwurf liegt kein bearbeitbares Modell vor.");
		}
		var (model, error) = DraftModelValidation.ReadSemanticXml(draft.Xml, limits, token);
		if (error is { } invalid)
		{
			return (new(draft.Xml, [invalid]), new([], [], []));
		}
		var (result, diff) = editor.Preview(model!.ToString(SaveOptions.DisableFormatting), operations, token);
		if (result.Diagnostics.Count != 0)
		{
			return (new(draft.Xml, result.Diagnostics), diff);
		}
		var diagram = layout.Apply(result.Xml, token);
		return diagram.Diagnostics.Count == 0 ? (diagram, diff) : (new(draft.Xml, diagram.Diagnostics), new([], [], []));
	}
}
