using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Engine.Modeling;

public sealed class ProcessModelChanges(BpmnDbContext database, ProcessModelDraftService drafts, ProcessModelingQueries queries,
	IModelingLlmClient client, IOptions<ModelingOptions> options, TimeProvider clock, IDataProtectionProvider protection,
	ProcessModelValidator validator, ModelingXmlLimits limits)
{
	private const int MaxOperationBytes = 16 * 1024;
	private static readonly string Instructions = ReadInstructions();
	private static readonly JsonSerializerOptions Json = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		AllowDuplicateProperties = false,
		RespectNullableAnnotations = true,
		RespectRequiredConstructorParameters = true,
		MaxDepth = 4
	};

	public async Task<(IReadOnlyList<ModelOperation> Operations, ModelingXmlResult Preview, ModelElementDiff Diff, string Confirmation)> ProposeAsync(
		ClaimsPrincipal caller, Guid id, int revision, string instruction, CancellationToken token)
	{
		var actor = await ModelingIdentity.ManageAsync(caller, database, token);
		var draft = await drafts.EditableAsync(actor, id, revision, token);
		if (string.IsNullOrWhiteSpace(instruction) || instruction.Length > options.Value.MaxDescriptionLength)
		{
			throw new ModelingRequestException(400, "MODEL-CHANGE-TEXT", "Eine Änderungsanweisung innerhalb des Zeichenlimits eingeben.");
		}
		var (model, error) = DraftModelValidation.ReadSemanticXml(draft.Xml!, limits, token);
		if (error.HasValue)
		{
			throw InvalidOperations();
		}
		await GenerationQuotaStore.ReserveAsync(database, actor.TenantId, options.Value.GenerationsPerHour, clock, token);
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
		deadline.CancelAfter(options.Value.GenerationTimeout);
		string response;
		try
		{
			var data = JsonSerializer.Serialize(new { instruction, model = model!.ToString(SaveOptions.DisableFormatting) });
			response = await client.CompleteAsync(Instructions, data, deadline.Token);
		}
		catch (ModelingProviderException)
		{
			throw new ModelingRequestException(503, "MODEL-LLM-UNAVAILABLE", "Das lokale Sprachmodell ist nicht verfügbar.");
		}
		catch (OperationCanceledException) when (!token.IsCancellationRequested)
		{
			throw new ModelingRequestException(504, "MODEL-LLM-TIMEOUT", "Das lokale Sprachmodell hat das Zeitlimit überschritten.");
		}
		var operations = ReadOperations(response);
		var (preview, diff) = await EvaluateAsync(draft, operations, token);
		var canonical = JsonSerializer.Serialize(operations, Json);
		if (Encoding.UTF8.GetByteCount(canonical) > MaxOperationBytes)
		{
			throw InvalidOperations();
		}
		var confirmation = Protector(actor, draft).Protect(canonical, TimeSpan.FromMinutes(15));
		return (operations, preview, diff, confirmation);
	}

	public async Task<ProcessModelDraft> ConfirmAsync(ClaimsPrincipal caller, Guid id, int revision, string confirmation, CancellationToken token)
	{
		var actor = await ModelingIdentity.ManageAsync(caller, database, token);
		var draft = await drafts.EditableAsync(actor, id, revision, token);
		if (string.IsNullOrWhiteSpace(confirmation) || confirmation.Length > 4 * MaxOperationBytes)
		{
			throw InvalidConfirmation();
		}
		string json;
		try
		{
			json = Protector(actor, draft).Unprotect(confirmation);
		}
		catch (CryptographicException)
		{
			throw InvalidConfirmation();
		}
		var (preview, _) = await EvaluateAsync(draft, ReadOperations(json), token);
		return await drafts.SaveEditAsync(actor, draft, preview, token);
	}

	private async Task<(ModelingXmlResult, ModelElementDiff)> EvaluateAsync(ProcessModelDraft draft, IReadOnlyList<ModelOperation> operations, CancellationToken token)
	{
		var (result, diff) = queries.Preview(draft, operations, token);
		if (result.Diagnostics.Count != 0 || (diff.Added.Count == 0 && diff.Changed.Count == 0 && diff.Removed.Count == 0))
		{
			throw InvalidOperations();
		}
		var diagnostics = await DraftModelValidation.ValidateAsync(new ProcessModelDraft { Xml = result.Xml }, limits, validator, token);
		if (diagnostics.Any(d => d.Code == "MODEL-GENERATION-POLICY"))
		{
			throw InvalidOperations();
		}
		return (result with { Diagnostics = diagnostics }, diff);
	}

	private ITimeLimitedDataProtector Protector(ModelingIdentity actor, ProcessModelDraft draft) => protection
		.CreateProtector("VertexBPMN.Modeling.Change.v1", actor.TenantId, actor.Subject, draft.Id.ToString("D"),
			draft.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToTimeLimitedDataProtector();

	private static ModelOperation[] ReadOperations(string json)
	{
		if (json.Length > MaxOperationBytes || Encoding.UTF8.GetByteCount(json) > MaxOperationBytes)
		{
			throw InvalidOperations();
		}
		try
		{
			var operations = JsonSerializer.Deserialize<ModelOperation[]>(json, Json);
			return operations is { Length: > 0 and <= 32 } && operations.All(op => op is not null) ? operations : throw InvalidOperations();
		}
		catch (JsonException) { throw InvalidOperations(); }
		catch (NotSupportedException) { throw InvalidOperations(); }
	}

	private static string ReadInstructions()
	{
		using var stream = typeof(ProcessModelChanges).Assembly.GetManifestResourceStream("VertexBPMN.Engine.Modeling.Prompts.change-v1.txt")!;
		using var reader = new StreamReader(stream);
		return reader.ReadToEnd();
	}

	private static ModelingRequestException InvalidOperations() => new(422, "MODEL-CHANGE-OPERATIONS", "Die vorgeschlagenen Operationen oder Elementbezüge sind ungültig.");
	private static ModelingRequestException InvalidConfirmation() => new(400, "MODEL-CHANGE-CONFIRM", "Die Vorschau ist ungültig oder abgelaufen. Bitte erneut erzeugen.");
}
