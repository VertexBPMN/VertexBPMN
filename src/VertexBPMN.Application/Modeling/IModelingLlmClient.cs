namespace VertexBPMN.Application.Modeling;

public interface IModelingLlmClient
{
	string ModelVersion { get; }
	Task<string> CompleteAsync(string systemInstructions, string userData, CancellationToken cancellationToken);

	Task<string> CompleteJsonAsync(string systemInstructions, string userData, CancellationToken cancellationToken) =>
		CompleteAsync(systemInstructions, userData, cancellationToken);
}
