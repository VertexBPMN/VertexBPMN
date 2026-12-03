using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Model.Bpmn;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Sdk.Modeling;

namespace VertexBPMN.Api.Controllers;

[ApiController, Route("api/modeling"), Authorize(Policy = "ReadOnly"), ModelingProblem]
[RequestSizeLimit(1024 * 1024)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public MVC controller.")]
public sealed class ModelingController(ProcessModelDraftService drafts) : ControllerBase
{
	[HttpPost("drafts"), Authorize(Policy = "ProcessManager")]
	[ModelingLlmFeature(AiModelFeatures.Generate)]
	public async Task<ModelingDraft> Create(ModelingCreateRequest request, CancellationToken token) =>
		ToDraft(await drafts.CreateAsync(User, request.Description, token));

	[HttpGet("drafts/{id:guid}")]
	public async Task<ModelingDraft> Get(Guid id, CancellationToken token) =>
		ToDraft(await drafts.GetAsync(User, id, token));

	[HttpPost("drafts/{id:guid}/validate")]
	public async Task<IReadOnlyList<ModelingDiagnostic>> Validate(Guid id, CancellationToken token) =>
		(await drafts.ValidateAsync(User, id, token)).Select(ToDiagnostic).ToArray();

	[HttpPost("drafts/{id:guid}/request-approval"), Authorize(Policy = "ProcessManager")]
	public async Task<ModelingDraft> RequestApproval(Guid id, ModelingRevisionRequest request, CancellationToken token) =>
		ToDraft(await drafts.RequestApprovalAsync(User, id, request.Revision, token));

	[HttpPost("drafts/{id:guid}/approve"), Authorize(Policy = "ProcessManager")]
	public async Task<ModelingDraft> Approve(Guid id, ModelingRevisionRequest request, CancellationToken token) =>
		ToDraft(await drafts.ApproveAsync(User, id, request.Revision, token));

	[HttpPost("drafts/{id:guid}/reject"), Authorize(Policy = "ProcessManager")]
	public async Task<ModelingDraft> Reject(Guid id, ModelingRevisionRequest request, CancellationToken token) =>
		ToDraft(await drafts.RejectAsync(User, id, request.Revision, token));

	[HttpPost("drafts/{id:guid}/deploy"), Authorize(Policy = "ProcessManager")]
	public async Task<ModelingDraft> Deploy(Guid id, ModelingRevisionRequest request, CancellationToken token) =>
		ToDraft(await drafts.DeployAsync(User, id, request.Revision, token));

	internal static ModelingDraft ToDraft(ProcessModelDraft draft) => new(draft.Id, draft.State.ToString(), draft.Revision, draft.Xml,
		(JsonSerializer.Deserialize<ValidationDiagnostic[]>(draft.DiagnosticsJson) ?? []).Select(ToDiagnostic).ToArray(),
		draft.CreatedBy, draft.ApprovedBy, draft.DeployedDefinitionId);

	internal static ModelingDiagnostic ToDiagnostic(ValidationDiagnostic d) => new(d.Code, d.Severity.ToString(), d.Message, d.ElementId);

}
