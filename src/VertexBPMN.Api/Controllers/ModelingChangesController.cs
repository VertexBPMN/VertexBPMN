using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Sdk.Modeling;

namespace VertexBPMN.Api.Controllers;

[ApiController, Route("api/modeling/drafts/{id:guid}"), Authorize(Policy = "ReadOnly"), ModelingProblem]
[RequestSizeLimit(128 * 1024)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public MVC controller.")]
public sealed class ModelingChangesController(ProcessModelChanges changes) : ControllerBase
{
	[HttpPost("changes/preview"), Authorize(Policy = "ProcessManager")]
	[ModelingLlmFeature(AiModelFeatures.Change)]
	public async Task<ModelingChangeProposal> Propose(Guid id, ModelingChangeRequest request, CancellationToken token)
	{
		var (operations, preview, diff, confirmation) = await changes.ProposeAsync(User, id, request.Revision, request.Instruction, token);
		return new(request.Revision, operations.Select(ToContract).ToArray(),
			new(preview.Xml, diff.Added, diff.Removed, diff.Changed, preview.Diagnostics.Select(ModelingController.ToDiagnostic).ToArray()), confirmation);
	}

	[HttpPost("changes/confirm"), Authorize(Policy = "ProcessManager")]
	public async Task<ModelingDraft> Confirm(Guid id, ModelingChangeConfirmation request, CancellationToken token) =>
		ModelingController.ToDraft(await changes.ConfirmAsync(User, id, request.Revision, request.Confirmation, token));

	private static ModelingOperation ToContract(ModelOperation op) => op switch
	{
		ModelOperation.AddTask t => new("AddTask", t.ElementId, ProcessId: t.ProcessId, Name: t.Name, TaskType: t.TaskType),
		ModelOperation.CreateGateway g => new("CreateGateway", g.ElementId, ProcessId: g.ProcessId, GatewayType: g.GatewayType),
		ModelOperation.ConnectElements f => new("ConnectElements", f.ElementId, SourceId: f.SourceId, TargetId: f.TargetId),
		ModelOperation.UpdateCondition c => new("UpdateCondition", c.ElementId, Expression: c.Expression),
		_ => throw new InvalidOperationException("Unbekannte Modelloperation.")
	};
}
