using System.Text.RegularExpressions;
using System.Xml.Linq;
using VertexBPMN.Domain.Model.Bpmn;

namespace VertexBPMN.Engine.Modeling;

internal static partial class GeneratedModelPolicy
{
	private static readonly XNamespace Bpmn = ModelingXmlReader.Bpmn;
	private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";

	internal static ValidationDiagnostic? Check(XDocument document, Dictionary<string, object> sampleVariables,
		Func<XElement, bool>? additionalElement = null)
	{
		if (document.DescendantNodes().OfType<XProcessingInstruction>().Any())
		{
			return Rejected();
		}
		foreach (var element in document.Descendants())
		{
			if (element.Name.Namespace == Bpmn && additionalElement?.Invoke(element) == true)
			{
				continue;
			}
			if (element.Name.Namespace != Bpmn || !AllowedChild(element) ||
				element.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration && !AllowedAttribute(element, attribute)))
			{
				return Rejected();
			}
			if (element.Name.LocalName == "conditionExpression")
			{
				if (!ReadCondition(element.Value.Trim(), sampleVariables))
				{
					return Rejected();
				}
			}
			else if (element.Name.LocalName is not ("incoming" or "outgoing") &&
				element.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)))
			{
				return Rejected();
			}
		}
		return null;
	}

	private static bool AllowedChild(XElement element) => element.Parent?.Name.LocalName switch
	{
		null => element.Name.LocalName == "definitions",
		"definitions" => element.Name.LocalName == "process",
		"process" => element.Name.LocalName is "startEvent" or "endEvent" or "userTask" or "serviceTask" or
			"exclusiveGateway" or "parallelGateway" or "sequenceFlow",
		"startEvent" or "endEvent" or "userTask" or "serviceTask" or "exclusiveGateway" or "parallelGateway" =>
			element.Name.LocalName is "incoming" or "outgoing",
		"sequenceFlow" => element.Name.LocalName == "conditionExpression",
		_ => false
	};

	private static bool AllowedAttribute(XElement element, XAttribute attribute)
	{
		if (attribute.Name.Namespace != XNamespace.None)
		{
			return attribute.Name == Xsi + "type" && element.Name.LocalName == "conditionExpression" &&
				attribute.Value.Split(':') is [var prefix, "tFormalExpression"] && prefix.Length > 0 && element.GetNamespaceOfPrefix(prefix) == Bpmn;
		}
		return attribute.Name.LocalName switch
		{
			"id" or "name" => element.Name.LocalName is not ("conditionExpression" or "incoming" or "outgoing"),
			"targetNamespace" => element.Name.LocalName == "definitions",
			"isExecutable" => element.Name.LocalName == "process" && attribute.Value is "true" or "1",
			"default" => element.Name.LocalName == "exclusiveGateway",
			"sourceRef" or "targetRef" => element.Name.LocalName == "sequenceFlow",
			_ => false
		};
	}

	private static bool ReadCondition(string expression, Dictionary<string, object> variables)
	{
		if (expression is "true" or "false")
		{
			return true;
		}
		if (expression.Length > 256)
		{
			return false;
		}
		var match = Comparison().Match(expression);
		if (!match.Success)
		{
			return false;
		}
		var name = match.Groups["variable"].Value;
		if (name is "constructor" or "prototype" or "__proto__" or "this" or "super" or "new" or "class" or
			"break" or "case" or "catch" or "const" or "continue" or "debugger" or "default" or "delete" or
			"do" or "else" or "export" or "extends" or "finally" or "for" or "function" or "if" or "import" or
			"in" or "instanceof" or "return" or "switch" or "throw" or "try" or "typeof" or "var" or "void" or
			"while" or "with" or "let" or "yield" or "await" or "enum" or "false" or "null" or "true")
		{
			return false;
		}
		object sample = string.Empty;
		if (match.Groups["number"].Success)
		{
			sample = 0;
		}
		else if (match.Groups["boolean"].Success)
		{
			sample = false;
		}
		return variables.TryAdd(name, sample) || variables[name].GetType() == sample.GetType();
	}

	[GeneratedRegex("""\A(?<variable>[A-Za-z_][A-Za-z0-9_]{0,63})\s*(?:>=|<=|==|!=|>|<)\s*(?:(?<number>-?[0-9]{1,14}(?:\.[0-9]{1,8})?)|(?<boolean>true|false)|"[^"\\\p{C}]{0,64}"|'[^'\\\p{C}]{0,64}')\z""", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, 100)]
	private static partial Regex Comparison();

	private static ValidationDiagnostic Rejected() => new("MODEL-GENERATION-POLICY", ValidationSeverity.Error,
		"Nur freigegebene BPMN-Elemente, Attribute und einfache Bedingungen verwenden.", Category: "Generation");
}
