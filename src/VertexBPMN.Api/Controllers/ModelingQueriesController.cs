using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Sdk.Modeling;

namespace VertexBPMN.Api.Controllers;

[ApiController, Route("api/modeling"), Authorize(Policy = "ReadOnly"), ModelingProblem]
[RequestSizeLimit(1024 * 1024)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public MVC controller.")]
public sealed class ModelingQueriesController(ProcessModelingQueries queries) : ControllerBase
{
	[HttpGet("drafts/{id:guid}/analysis")]
	public async Task<IReadOnlyList<ModelingDiagnostic>> Analyze(Guid id, [FromServices] ProcessModelAnalysis analysis, CancellationToken token) =>
		(await analysis.AnalyzeAsync(User, id, token)).Select(ModelingController.ToDiagnostic).ToArray();

	[HttpGet("definitions")]
	public async Task<IReadOnlyList<ModelingDefinition>> ListDefinitions(CancellationToken token, int offset = 0, int limit = 50) =>
		(await queries.ListDefinitionsAsync(User, offset, limit, token)).Select(d => new ModelingDefinition(d.Id, d.Key, d.Name, d.Version, null)).ToArray();

	[HttpGet("definitions/{id:guid}")]
	public async Task<ModelingDefinition> GetDefinition(Guid id, CancellationToken token)
	{
		var (d, xml) = await queries.GetDefinitionAsync(User, id, token);
		return new(d.Id, d.Key, d.Name, d.Version, xml);
	}

	[HttpPost("drafts/{id:guid}/preview")]
	public async Task<ModelingPreview> Preview(Guid id, ModelingPreviewRequest request, CancellationToken token)
	{
		var (result, diff) = await queries.PreviewAsync(User, id, request.Operations.Select(ToOperation).ToArray(), token);
		return new(result.Xml, diff.Added, diff.Removed, diff.Changed, result.Diagnostics.Select(ModelingController.ToDiagnostic).ToArray());
	}

	private static ModelOperation? ToOperation(ModelingOperation? op) => op switch
	{
		{ Kind: "AddTask", ProcessId: { } process, Name: { } name } => new ModelOperation.AddTask(op.ElementId, process, name, op.TaskType ?? "userTask"),
		{ Kind: "ConnectElements", SourceId: { } source, TargetId: { } target } => new ModelOperation.ConnectElements(op.ElementId, source, target),
		{ Kind: "CreateGateway", ProcessId: { } process, GatewayType: { } type } => new ModelOperation.CreateGateway(op.ElementId, process, type),
		{ Kind: "UpdateCondition", Expression: { } expression } => new ModelOperation.UpdateCondition(op.ElementId, expression),
		_ => null
	};
}
