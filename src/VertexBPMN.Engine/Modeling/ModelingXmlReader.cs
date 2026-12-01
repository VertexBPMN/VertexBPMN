using System.Text;
using System.Xml;
using System.Xml.Linq;
using VertexBPMN.Domain.Model.Bpmn;

namespace VertexBPMN.Engine.Modeling;

internal static class ModelingXmlReader
{
	internal static readonly XNamespace Bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";

	internal static (XDocument? Document, ValidationDiagnostic? Error) Read(
		string xml, ModelingXmlLimits limits, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limits.MaxBytes);
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limits.MaxElements);
		if (xml.Length > limits.MaxBytes || Encoding.UTF8.GetByteCount(xml) > limits.MaxBytes)
		{
			return (null, Error("MODEL-XML-SIZE", "Das XML überschreitet die zulässige Größe."));
		}

		var settings = new XmlReaderSettings
		{
			DtdProcessing = DtdProcessing.Prohibit,
			XmlResolver = null,
			MaxCharactersInDocument = limits.MaxBytes
		};
		try
		{
			// Count before materializing the tree, including extension elements and diagram metadata.
			using var input = new StringReader(xml);
			using var reader = XmlReader.Create(input, settings);
			var count = 0;
			while (reader.Read())
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (reader.NodeType == XmlNodeType.Element && ++count > limits.MaxElements)
				{
					return (null, Error("MODEL-XML-ELEMENTS", "Das XML enthält zu viele Elemente."));
				}
			}
			using var documentInput = new StringReader(xml);
			using var documentReader = XmlReader.Create(documentInput, settings);
			return (XDocument.Load(documentReader, LoadOptions.PreserveWhitespace), null);
		}
		catch (XmlException)
		{
			return (null, Error("MODEL-XML-SYNTAX", "Wohlgeformtes XML ohne Dokumenttypdeklaration angeben."));
		}
	}

	private static ValidationDiagnostic Error(string code, string hint) =>
		new(code, ValidationSeverity.Error, hint, Category: "Syntax");
}
