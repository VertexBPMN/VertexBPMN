using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace VertexBPMN.Api;

internal sealed class OpenApiDescriptionDocumentFilter : IDocumentFilter
{
	public void Apply(OpenApiDocument swaggerDoc, DocumentFilterContext context)
	{
		foreach (var operation in swaggerDoc.Paths.Values.SelectMany(path => path.Operations?.Values.AsEnumerable() ?? []))
		{
			operation.Summary = operation.Summary?.ReplaceLineEndings("\n");
			operation.Description = operation.Description?.ReplaceLineEndings("\n");
		}
		foreach (var schema in swaggerDoc.Components?.Schemas?.Values.OfType<OpenApiSchema>() ?? [])
		{
			schema.Description = schema.Description?.ReplaceLineEndings("\n");
		}
		if (swaggerDoc.Tags is null)
		{
			return;
		}
		foreach (var tag in swaggerDoc.Tags)
		{
			tag.Description = tag.Description?.ReplaceLineEndings("\n");
		}
	}
}
