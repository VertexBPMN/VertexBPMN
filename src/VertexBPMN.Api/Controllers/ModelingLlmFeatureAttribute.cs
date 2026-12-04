using System.Security.Claims;
using Microsoft.AspNetCore.Mvc.Filters;
using VertexBPMN.Engine.Modeling;

namespace VertexBPMN.Api.Controllers;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class ModelingLlmFeatureAttribute(string feature) : Attribute, IAsyncActionFilter
{
	public string Feature { get; } = feature;

	public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
	{
		var tenant = context.HttpContext.User.FindFirstValue("tenant_id");
		var scopes = context.HttpContext.RequestServices.GetRequiredService<ModelingLlmScope>();
		using var operation = string.IsNullOrWhiteSpace(tenant) ? null : scopes.Enter(tenant, Feature);
		await next();
	}
}
