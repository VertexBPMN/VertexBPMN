using Microsoft.Extensions.Configuration;
using VertexBPMN.Studio.Services;

namespace VertexBPMN.Tests.Studio;

public sealed class StudioModelingTimeoutTests
{
	[Theory]
	[InlineData(null, 2)]
	[InlineData("00:15:00", 16)]
	public void AllowsTimeForTheGenerationAndItsResponse(string? configured, int expectedMinutes)
	{
		using var configuration = new ConfigurationManager();
		if (configured is not null)
		{
			configuration["AiModeling:GenerationTimeout"] = configured;
		}
		Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), StudioModelingTimeout.FromConfiguration(configuration));
	}

	[Theory]
	[InlineData("00:00:00")]
	[InlineData("-00:00:01")]
	[InlineData("25.00:00:00")]
	public void RejectsUnsupportedTimeoutAtStartup(string value)
	{
		using var configuration = new ConfigurationManager { ["AiModeling:GenerationTimeout"] = value };
		Assert.Throws<InvalidOperationException>(() => StudioModelingTimeout.FromConfiguration(configuration));
	}
}
