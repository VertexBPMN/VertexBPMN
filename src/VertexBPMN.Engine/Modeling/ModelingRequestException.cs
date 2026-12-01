namespace VertexBPMN.Engine.Modeling;

public sealed class ModelingRequestException(int statusCode, string code, string message) : Exception(message)
{
	public int StatusCode { get; } = statusCode;
	public string Code { get; } = code;
}
