using System.Text.Json;

namespace VertexBPMN.Tests.AiModels;

public sealed partial class AiModelApiTests
{
	[Fact]
	public async Task SwaggerKeepsPublishedModelingGroupsFirstWhenAddingTheRegistryAsync()
	{
		using var swagger = JsonDocument.Parse(await host.Backend.GetByteArrayAsync("/api/swagger/v1/swagger.json", Token));
		var tags = swagger.RootElement.GetProperty("tags").EnumerateArray().Select(tag => tag.GetProperty("name").GetString()).ToArray();
		Assert.Equal(["Modeling", "ModelingQueries"], tags.Take(2), StringComparer.Ordinal);
		Assert.Contains("AiModels", tags, StringComparer.Ordinal);
	}
}
