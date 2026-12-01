using System.Xml.Linq;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Model.Bpmn;

namespace VertexBPMN.Engine.Modeling;

internal static class DraftModelValidation
{
	private static readonly XNamespace Diagram = "http://www.omg.org/spec/BPMN/20100524/DI";

	internal static async Task<IReadOnlyList<ValidationDiagnostic>> ValidateAsync(ProcessModelDraft draft, ModelingXmlLimits limits, ProcessModelValidator validator, CancellationToken token)
	{
		if (draft.Xml is null)
		{
			return System.Text.Json.JsonSerializer.Deserialize<ValidationDiagnostic[]>(draft.DiagnosticsJson) ?? [];
		}
		var (model, error) = ReadSemanticXml(draft.Xml, limits, token);
		if (error is { } invalid)
		{
			return [invalid];
		}
		var samples = new Dictionary<string, object>(StringComparer.Ordinal);
		if (GeneratedModelPolicy.Check(model!, samples) is { } rejected)
		{
			return [rejected];
		}
		return await validator.ValidateAsync(model!.ToString(SaveOptions.DisableFormatting), samples, token);
	}

	internal static (XDocument? Model, ValidationDiagnostic? Error) ReadSemanticXml(string xml, ModelingXmlLimits limits, CancellationToken token)
	{
		var (model, error) = ModelingXmlReader.Read(xml, limits with { MaxElements = (int)Math.Min(int.MaxValue, (limits.MaxElements * 8L) + 2) }, token);
		model?.Root?.Elements(Diagram + "BPMNDiagram").Remove();
		return (model, error);
	}
}
