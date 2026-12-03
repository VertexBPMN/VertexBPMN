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
		// The published Studio contract leads with these two modeling groups.
		var tags = swaggerDoc.Tags.OrderBy(tag => tag.Name switch
		{
			"Modeling" => 0,
			"ModelingQueries" => 1,
			_ => 2
		}).ToArray();
		swaggerDoc.Tags.Clear();
		foreach (var tag in tags)
		{
			tag.Description = tag.Description?.ReplaceLineEndings("\n");
			swaggerDoc.Tags.Add(tag);
		}
	}
}
