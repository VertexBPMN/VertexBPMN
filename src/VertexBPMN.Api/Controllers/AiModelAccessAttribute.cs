using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Infrastructure.Persistence.Services;

namespace VertexBPMN.Api.Controllers;

[AttributeUsage(AttributeTargets.Class)]
internal sealed class AiModelAccessAttribute : Attribute, IAsyncResourceFilter, IActionFilter, IExceptionFilter, IOrderedFilter
{
	// Validate the caller before model binding and sanitize malformed bodies before ApiController emits validation details.
	public int Order => -3000;

	public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
	{
		var http = context.HttpContext;
		var tenant = http.User.FindFirstValue("tenant_id");
		var subject = http.User.FindFirstValue("sub") ?? http.User.FindFirstValue(ClaimTypes.NameIdentifier);
		if (string.IsNullOrWhiteSpace(subject) || subject.Length > 512 || string.IsNullOrWhiteSpace(tenant) || tenant.Length > 64 ||
			tenant.AsSpan().Trim().Length != tenant.Length || http.Request.Query["tenantId"].Any(value => !string.Equals(value, tenant, StringComparison.Ordinal)))
		{
			context.Result = Problem(403, "AI-MODEL-FORBIDDEN", "Eine gültige Mandantenidentität ist erforderlich.");
			return;
		}
		var database = http.RequestServices.GetRequiredService<BpmnDbContext>();
		if (!await database.FeatureFlags.AsNoTracking().AnyAsync(f => f.Name == "ai-models" && f.Enabled, http.RequestAborted))
		{
			context.Result = Problem(503, "AI-MODEL-FLAG-OFF", "Die Modellregistrierung ist deaktiviert.");
			return;
		}
		await next();
	}

	public void OnActionExecuting(ActionExecutingContext context)
	{
		if (!context.ModelState.IsValid)
		{
			context.Result = Problem(400, "AI-MODEL-INPUT", "Die Anfrage enthält ungültige oder fehlende Angaben.");
		}
	}

	public void OnActionExecuted(ActionExecutedContext context) { }

	public void OnException(ExceptionContext context)
	{
		context.Result = context.Exception switch
		{
			ModelingRequestException error => Problem(error.StatusCode, error.Code, error.Message),
			AiModelEndpointException => Problem(400, "AI-MODEL-ENDPOINT", "Diese Zieladresse ist nicht zugelassen."),
			AiModelUsageException error => Problem(error.Failure switch
			{
				AiModelUsageFailure.UnknownConnection or AiModelUsageFailure.UnknownBinding or AiModelUsageFailure.UnknownFeature => 404,
				AiModelUsageFailure.InvalidConnection => 400,
				AiModelUsageFailure.InvalidSubject => 403,
				_ => 409
			}, "AI-MODEL-" + error.Failure, error.Message),
			DbUpdateException or CredentialConflictException => Problem(409, "AI-MODEL-CONFLICT", "Der Eintrag steht in Konflikt mit dem gespeicherten Stand."),
			CredentialProtectionException => Problem(503, "AI-MODEL-KEYSTORE", "Der Schlüsselspeicher ist nicht verfügbar."),
			_ => null
		};
		if (context.Result is ObjectResult { StatusCode: 429 })
		{
			context.HttpContext.Response.Headers.RetryAfter = "60";
		}
		context.ExceptionHandled = context.Result is not null;
	}

	private static ObjectResult Problem(int status, string code, string title)
	{
		var details = new ProblemDetails { Status = status, Title = title };
		details.Extensions["code"] = code;
		return new(details) { StatusCode = status, ContentTypes = { "application/problem+json" } };
	}
}
