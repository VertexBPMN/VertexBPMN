namespace VertexBPMN.Sdk;
public sealed record N8nImportReportItem(string NodeName, string NodeType, string Disposition, string Message)
{
	public string? Code { get; init; }
}
