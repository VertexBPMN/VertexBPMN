namespace VertexBPMN.Application.Import;

public sealed class N8nImportLimits
{
	public int MaxBytes { get; set; } = 2 * 1024 * 1024;
	public int MaxNodes { get; set; } = 500;
	public int MaxLabelLength { get; set; } = 256;
	public int MaxConnections { get; set; } = 2000;
	public int MaxDepth { get; set; } = 64;
}
