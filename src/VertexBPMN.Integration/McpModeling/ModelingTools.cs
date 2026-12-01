using System.ComponentModel;
using ModelContextProtocol.Server;
using VertexBPMN.Sdk.Modeling;

namespace VertexBPMN.McpModeling;

[McpServerToolType]
internal sealed class ModelingTools(ModelingGateway gateway)
{
	[McpServerTool(Name = "modeling_list_definitions", ReadOnly = true, OpenWorld = false), Description("Prozessdefinitionen des eigenen Mandanten auflisten.")]
	public Task<IReadOnlyList<ModelingDefinition>> ListDefinitions(CancellationToken token, int offset = 0, int limit = 50) =>
		gateway.CallAsync(client => client.ListModelingDefinitionsAsync(offset, limit, token));

	[McpServerTool(Name = "modeling_get_definition", ReadOnly = true, OpenWorld = false), Description("Eine Prozessdefinition als BPMN-XML lesen.")]
	public Task<ModelingDefinition> GetDefinition(Guid id, CancellationToken token) =>
		gateway.CallAsync(client => client.GetModelingDefinitionAsync(id, token));

	[McpServerTool(Name = "modeling_create_draft", Destructive = false, OpenWorld = false), Description("Aus der Beschreibung einen neuen BPMN-Entwurf erzeugen.")]
	public Task<ModelingDraft> CreateDraft(string description, CancellationToken token) =>
		gateway.ManageAsync(client => client.CreateModelingDraftAsync(description, token));

	[McpServerTool(Name = "modeling_validate", ReadOnly = true, OpenWorld = false), Description("Diagnosen zu einem gespeicherten Entwurf abrufen.")]
	public Task<IReadOnlyList<ModelingDiagnostic>> Validate(Guid id, CancellationToken token) =>
		gateway.CallAsync(client => client.ValidateModelingDraftAsync(id, token));

	[McpServerTool(Name = "modeling_preview_operations", ReadOnly = true, OpenWorld = false), Description("Vorschau der kontrollierten Modelländerungen ohne Speichern.")]
	public Task<ModelingPreview> PreviewOperations(Guid id, ModelingOperation[] operations, CancellationToken token) =>
		gateway.CallAsync(client => client.PreviewModelingOperationsAsync(id, operations, token));

	[McpServerTool(Name = "modeling_request_approval", Destructive = false, OpenWorld = false), Description("Eine geprüfte Entwurfsrevision zur menschlichen Freigabe einreichen.")]
	public Task<ModelingDraft> RequestApproval(Guid id, int revision, CancellationToken token) =>
		gateway.ManageAsync(client => client.RequestModelingApprovalAsync(id, revision, token));
}
