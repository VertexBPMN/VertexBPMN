using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using VertexBPMN.Engine.Modeling;

namespace VertexBPMN.Api.Controllers;

[AttributeUsage(AttributeTargets.Class)]
internal sealed class ModelingProblemAttribute : ExceptionFilterAttribute
{
	public override void OnException(ExceptionContext context)
	{
		if (context.Exception is ModelingRequestException error)
		{
			var problem = new ProblemDetails { Status = error.StatusCode, Title = error.Message };
			problem.Extensions["code"] = error.Code;
			context.Result = new ObjectResult(problem) { StatusCode = error.StatusCode, ContentTypes = { "application/problem+json" } };
			context.ExceptionHandled = true;
		}
	}
}
