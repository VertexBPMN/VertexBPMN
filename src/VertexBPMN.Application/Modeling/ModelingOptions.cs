namespace VertexBPMN.Application.Modeling;

public sealed class ModelingOptions
{
	public Uri OllamaEndpoint { get; set; } = new("http://127.0.0.1:11434/");
	public string Model { get; set; } = string.Empty;
	public bool EnableServiceDecisionRepair { get; set; }
	public bool EnableAutomationGraph { get; set; }
	public int MaxRepairAttempts { get; set; } = 3;
	public TimeSpan GenerationTimeout { get; set; } = TimeSpan.FromSeconds(60);
	public int MaxDescriptionLength { get; set; } = 8_000;
	public int MaxResponseBytes { get; set; } = 1024 * 1024;
	public int GenerationsPerHour { get; set; } = 20;
	public bool RequireSeparateApprover { get; set; }
}
