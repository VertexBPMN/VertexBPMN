using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;

namespace VertexBPMN.Api.Controllers;

#pragma warning disable CA1515 // ASP.NET Core controller and wire contracts.
[ApiController]
[Route("api/test-runs/examples/{draftId:guid}")]
[Authorize(Policy = "ProcessManager")]
public sealed class ExampleTestRunsController(IConfiguration configuration, IRepositoryService repository, IRuntimeService runtime) : ControllerBase
{
	[HttpGet]
	public async Task<ActionResult<JsonElement>> GetVariables(Guid draftId, CancellationToken cancellationToken)
	{
		var example = await FindExampleAsync(draftId, cancellationToken);
		if (example is null)
		{
			return NotFound();
		}
		using var variables = JsonDocument.Parse(example.Value.Settings["Variables"] ?? "{}");
		return variables.RootElement.Clone();
	}

	[HttpPost]
	public async Task<ActionResult<ExampleRun>> Start(Guid draftId, [FromBody] Dictionary<string, object> variables,
		[Required, FromHeader(Name = "Idempotency-Key")] Guid requestId, CancellationToken cancellationToken)
	{
		if (requestId == Guid.Empty)
		{
			return BadRequest();
		}
		var example = await FindExampleAsync(draftId, cancellationToken);
		if (example is null)
		{
			return NotFound();
		}
		var definition = example.Value.Definition;
		var key = $"studio-test-{draftId:N}-{requestId:N}";
		var instance = await runtime.StartProcessByIdAsync(definition.Id, variables, key, definition.TenantId, key, cancellationToken);
		return Ok(new ExampleRun(instance.Id, instance.State));
	}

	private async Task<(IConfigurationSection Settings, ProcessDefinition Definition)?> FindExampleAsync(Guid draftId, CancellationToken token)
	{
		var tenant = User.FindFirstValue("tenant_id");
		if (!Guid.TryParse(tenant, out var tenantId))
		{
			return null;
		}
		var settings = configuration.GetSection($"Playground:ExampleTestRuns:{tenantId:D}:{draftId:D}");
		if (!Guid.TryParse(settings["DefinitionId"], out var id))
		{
			return null;
		}
		var definition = await repository.GetByIdAsync(id, token);
		return definition is not null && string.Equals(definition.TenantId, tenant, StringComparison.Ordinal)
			? (settings, definition) : null;
	}

	public sealed record ExampleRun(Guid Id, string State);
}
#pragma warning restore CA1515
