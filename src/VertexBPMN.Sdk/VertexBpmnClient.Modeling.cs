using System.Net.Http.Json;
using VertexBPMN.Sdk.Modeling;

namespace VertexBPMN.Sdk;

public sealed partial class VertexBpmnClient
{
	public Task<ModelingDraft> CreateModelingDraftAsync(string description, CancellationToken cancellationToken = default) =>
		ModelingAsync<ModelingDraft>(HttpMethod.Post, "api/modeling/drafts", new ModelingCreateRequest(description), cancellationToken);

	public Task<ModelingDraft> GetModelingDraftAsync(Guid id, CancellationToken cancellationToken = default) =>
		ModelingAsync<ModelingDraft>(HttpMethod.Get, $"api/modeling/drafts/{id:D}", null, cancellationToken);

	public Task<IReadOnlyList<ModelingDiagnostic>> ValidateModelingDraftAsync(Guid id, CancellationToken cancellationToken = default) =>
		ModelingAsync<IReadOnlyList<ModelingDiagnostic>>(HttpMethod.Post, $"api/modeling/drafts/{id:D}/validate", null, cancellationToken);

	public Task<ModelingPreview> PreviewModelingOperationsAsync(Guid id, IReadOnlyList<ModelingOperation> operations, CancellationToken cancellationToken = default) =>
		ModelingAsync<ModelingPreview>(HttpMethod.Post, $"api/modeling/drafts/{id:D}/preview", new ModelingPreviewRequest(operations), cancellationToken);

	public Task<ModelingDraft> RequestModelingApprovalAsync(Guid id, int revision, CancellationToken cancellationToken = default) =>
		ModelingAsync<ModelingDraft>(HttpMethod.Post, $"api/modeling/drafts/{id:D}/request-approval", new ModelingRevisionRequest(revision), cancellationToken);

	public Task<ModelingDraft> ApproveModelingDraftAsync(Guid id, int revision, CancellationToken cancellationToken = default) =>
		ModelingAsync<ModelingDraft>(HttpMethod.Post, $"api/modeling/drafts/{id:D}/approve", new ModelingRevisionRequest(revision), cancellationToken);

	public Task<ModelingDraft> RejectModelingDraftAsync(Guid id, int revision, CancellationToken cancellationToken = default) =>
		ModelingAsync<ModelingDraft>(HttpMethod.Post, $"api/modeling/drafts/{id:D}/reject", new ModelingRevisionRequest(revision), cancellationToken);

	public Task<ModelingDraft> DeployModelingDraftAsync(Guid id, int revision, CancellationToken cancellationToken = default) =>
		ModelingAsync<ModelingDraft>(HttpMethod.Post, $"api/modeling/drafts/{id:D}/deploy", new ModelingRevisionRequest(revision), cancellationToken);

	public Task<IReadOnlyList<ModelingDefinition>> ListModelingDefinitionsAsync(int offset = 0, int limit = 50, CancellationToken cancellationToken = default) =>
		ModelingAsync<IReadOnlyList<ModelingDefinition>>(HttpMethod.Get, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"api/modeling/definitions?offset={offset}&limit={limit}"), null, cancellationToken);

	public Task<ModelingDefinition> GetModelingDefinitionAsync(Guid id, CancellationToken cancellationToken = default) =>
		ModelingAsync<ModelingDefinition>(HttpMethod.Get, $"api/modeling/definitions/{id:D}", null, cancellationToken);

	public Task<ModelingChangeProposal> ProposeModelingChangeAsync(Guid id, int revision, string instruction, CancellationToken cancellationToken = default) =>
		ModelingAsync<ModelingChangeProposal>(HttpMethod.Post, $"api/modeling/drafts/{id:D}/changes/preview", new ModelingChangeRequest(revision, instruction), cancellationToken);

	public Task<ModelingDraft> ConfirmModelingChangeAsync(Guid id, int revision, string confirmation, CancellationToken cancellationToken = default) =>
		ModelingAsync<ModelingDraft>(HttpMethod.Post, $"api/modeling/drafts/{id:D}/changes/confirm", new ModelingChangeConfirmation(revision, confirmation), cancellationToken);

	public Task<IReadOnlyList<ModelingDiagnostic>> AnalyzeModelingDraftAsync(Guid id, CancellationToken cancellationToken = default) =>
		ModelingAsync<IReadOnlyList<ModelingDiagnostic>>(HttpMethod.Get, $"api/modeling/drafts/{id:D}/analysis", null, cancellationToken);

	private async Task<T> ModelingAsync<T>(HttpMethod method, string uri, object? body, CancellationToken token)
	{
		using var request = CreateRequest(method, uri, body);
		using var response = await httpClient.SendAsync(request, token);
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadFromJsonAsync<T>(JsonOptions, token) ?? throw new InvalidOperationException("Die Modellierungs-API lieferte kein Ergebnis.");
	}
}
