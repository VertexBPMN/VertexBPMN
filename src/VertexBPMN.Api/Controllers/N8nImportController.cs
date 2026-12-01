using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using VertexBPMN.Application.Import;
using VertexBPMN.Domain.Interfaces;

namespace VertexBPMN.Api.Controllers;
[ApiController]
[Route("api/import/n8n")]
[Authorize(Policy = "ProcessManager")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public controller required for ASP.NET Core MVC discovery and activation.")]
public sealed class N8nImportController(IN8nWorkflowImporter importer, ICredentialService credentialService) : ControllerBase
{
	[HttpPost]
	public async Task<ActionResult<N8nImportResult>> Import([FromBody] N8nImportRequest request, CancellationToken cancellationToken)
	{
		var tenant = ResolveTenant(request.TenantId, out var forbidden);
		if (forbidden)
		{
			return Forbid();
		}

		if (tenant is null)
		{
			return BadRequest(new ProblemDetails { Title = "TenantId is required." });
		}

		try
		{
			return Ok(await importer.ImportAsync(request.WorkflowJson, await credentialService.ListAsync(tenant, cancellationToken),
				tenant, HttpContext.RequestServices.GetRequiredService<IRepositoryService>(), cancellationToken));
		}
		catch (Exception exception) when (exception is ArgumentException or System.Xml.XmlException)
		{
			return BadRequest(new ProblemDetails { Status = 400, Title = "Invalid n8n workflow." });
		}
		catch (System.Text.Json.JsonException)
		{
			return BadRequest(new ProblemDetails { Status = 400, Title = "Invalid n8n JSON." });
		}
	}

	private string? ResolveTenant(string? requestedTenantId, out bool forbidden)
	{
		forbidden = false;
		if (User.IsInRole("Admin"))
		{
			return string.IsNullOrWhiteSpace(requestedTenantId) ? "default" : requestedTenantId.Trim();
		}

		var tenant = User.FindFirstValue("tenant_id");
		if (string.IsNullOrWhiteSpace(tenant))
		{
			forbidden = true;
		}

		return tenant;
	}

	[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public contract type N8nImportRequest retained for exposed HTTP action signatures and controller activation (N8nImportController).")]
	public sealed record N8nImportRequest(string WorkflowJson, string? TenantId);
}
