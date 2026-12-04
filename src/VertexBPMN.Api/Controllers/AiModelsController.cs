using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VertexBPMN.Api.AiModels;
using VertexBPMN.Sdk.AiModels;

namespace VertexBPMN.Api.Controllers;

[ApiController, Route("api/ai-models"), Authorize(Policy = "ProcessManager"), AiModelAccess]
[RequestSizeLimit(64 * 1024)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public MVC controller.")]
public sealed class AiModelsController(AiModelConnectionService connections, AiModelAssignments assignments, AiModelMutation changes, AiModelProbe probe) : ControllerBase
{
	private string Tenant => User.FindFirstValue("tenant_id")!;
	private string Subject => (User.FindFirstValue("sub") ?? User.FindFirstValue(ClaimTypes.NameIdentifier))!;

	[HttpGet("connections")]
	public Task<IReadOnlyList<AiModelConnectionInfo>> ListConnections(CancellationToken token) => connections.ListAsync(Tenant, token);

	[HttpGet("connections/{id:guid}")]
	public Task<AiModelConnectionInfo> GetConnection(Guid id, CancellationToken token) => connections.GetAsync(Tenant, id, token);

	[HttpPost("connections"), Authorize(Policy = "AdminOnly")]
	[ProducesResponseType<AiModelConnectionInfo>(StatusCodes.Status201Created)]
	public async Task<ActionResult<AiModelConnectionInfo>> CreateConnection(AiModelConnectionWrite request, CancellationToken token)
	{
		var result = await changes.CommitAsync(Tenant, Subject, () => connections.CreateAsync(Tenant, request, token),
			row => ("ai-model.connection.created", row.Id.ToString("D")), token);
		return CreatedAtAction(nameof(GetConnection), new { id = result.Id }, result);
	}

	[HttpPut("connections/{id:guid}"), Authorize(Policy = "AdminOnly")]
	public Task<AiModelConnectionInfo> UpdateConnection(Guid id, AiModelConnectionWrite request, CancellationToken token) =>
		changes.CommitAsync(Tenant, Subject, () => connections.UpdateAsync(Tenant, id, request, token),
			_ => ("ai-model.connection.updated", id.ToString("D")), token);

	[HttpPut("connections/{id:guid}/key"), Authorize(Policy = "AdminOnly")]
	public Task<AiModelConnectionInfo> ReplaceKey(Guid id, AiModelKeyWrite request, CancellationToken token) =>
		changes.CommitAsync(Tenant, Subject, () => connections.ReplaceKeyAsync(Tenant, id, request, token),
			_ => ("ai-model.connection.key-replaced", id.ToString("D")), token);

	[HttpDelete("connections/{id:guid}"), Authorize(Policy = "AdminOnly")]
	[ProducesResponseType(StatusCodes.Status204NoContent)]
	public async Task<IActionResult> DeleteConnection(Guid id, [FromQuery] long expectedVersion, CancellationToken token)
	{
		await changes.CommitAsync(Tenant, Subject, async () =>
		{
			await connections.DeleteAsync(Tenant, id, expectedVersion, token);
			return id;
		}, key => ("ai-model.connection.deleted", key.ToString("D")), token);
		return NoContent();
	}

	[HttpPost("connections/{id:guid}/test"), Authorize(Policy = "AdminOnly")]
	public Task<AiModelTestResult> TestConnection(Guid id, CancellationToken token) => probe.TestAsync(Tenant, Subject, id, token);

	[HttpGet("bindings")]
	public Task<IReadOnlyList<AiModelBindingInfo>> ListBindings(CancellationToken token) => assignments.ListAsync(Tenant, token);

	[HttpPut("bindings/{featureKey}"), Authorize(Policy = "AdminOnly")]
	public Task<AiModelBindingInfo> SetBinding(string featureKey, AiModelBindingWrite request, CancellationToken token) =>
		changes.CommitAsync(Tenant, Subject, () => assignments.SetAsync(Tenant, Subject, featureKey, request, token),
			row => (row.ConsentedAt.HasValue ? "ai-model.binding.consented" : "ai-model.binding.assigned", row.FeatureKey), token);

	[HttpDelete("bindings/{featureKey}/consent"), Authorize(Policy = "AdminOnly")]
	public Task<AiModelBindingInfo> RevokeConsent(string featureKey, [FromQuery] long expectedVersion, CancellationToken token) =>
		changes.CommitAsync(Tenant, Subject, () => assignments.RevokeAsync(Tenant, featureKey, expectedVersion, token),
			row => ("ai-model.binding.revoked", row.FeatureKey), token);

	[HttpDelete("bindings/{featureKey}"), Authorize(Policy = "AdminOnly")]
	[ProducesResponseType(StatusCodes.Status204NoContent)]
	public async Task<IActionResult> RemoveBinding(string featureKey, [FromQuery] long expectedVersion, CancellationToken token)
	{
		await changes.CommitAsync(Tenant, Subject, async () =>
		{
			await assignments.UnbindAsync(Tenant, featureKey, expectedVersion, token);
			return featureKey;
		}, key => ("ai-model.binding.unbound", key), token);
		return NoContent();
	}

	[HttpGet("settings")]
	public Task<AiModelSettings> GetSettings(CancellationToken token) => assignments.GetSettingsAsync(Tenant, token);

	[HttpPut("settings"), Authorize(Policy = "AdminOnly")]
	public Task<AiModelSettings> SetSettings(AiModelSettingsWrite request, CancellationToken token) =>
		changes.CommitAsync(Tenant, Subject, () => assignments.SetSettingsAsync(Tenant, request, token),
			_ => ("ai-model.settings.updated", "settings"), token);
}
