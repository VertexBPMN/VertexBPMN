namespace VertexBPMN.Studio.Services;

internal static class StudioModelingTimeout
{
	internal static TimeSpan FromConfiguration(IConfiguration configuration)
	{
		var generation = configuration.GetValue("AiModeling:GenerationTimeout", TimeSpan.FromMinutes(1));
		var responseAllowance = TimeSpan.FromMinutes(1);
		if (generation <= TimeSpan.Zero || generation > TimeSpan.FromMilliseconds(int.MaxValue) - responseAllowance)
		{
			throw new InvalidOperationException("AiModeling:GenerationTimeout is outside the supported HTTP timeout range.");
		}
		return generation + responseAllowance;
	}
}
