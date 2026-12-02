using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VertexBPMN.Application.Import;

internal static partial class N8nConditionTranslator
{
	// Capture only data paths. No imported expression is evaluated.
	[GeneratedRegex("""\A=\{\{\s*\$json(?<path>(?:(?:\.[a-zA-Z_][a-zA-Z0-9_]*)|(?:\[(?:'[a-zA-Z_][a-zA-Z0-9_]*'|"[a-zA-Z_][a-zA-Z0-9_]*")\]))+)\s*\}\}\z""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, 1000)]
	private static partial Regex PathExpression();

	[GeneratedRegex("[a-zA-Z_][a-zA-Z0-9_]*", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, 1000)]
	private static partial Regex FieldName();

	internal static string? ForIf(JsonElement parameters, decimal? version)
	{
		if (!HasOnly(parameters, "conditions", "combineOperation", "options", "looseTypeValidation") ||
			!parameters.TryGetProperty("conditions", out var filter) || filter.ValueKind != JsonValueKind.Object ||
			!StrictOptions(parameters))
		{
			return null;
		}

		if (filter.TryGetProperty("conditions", out _))
		{
			return (version is null or 2 or 2.1m or 2.2m) && !parameters.TryGetProperty("combineOperation", out _)
				? ModernFilter(filter) : null;
		}

		if (version is not (null or 1) || !HasOnly(filter, "boolean", "number", "string"))
		{
			return null;
		}

		var terms = new List<string>();
		foreach (var group in filter.EnumerateObject())
		{
			if (group.Value.ValueKind != JsonValueKind.Array)
			{
				return null;
			}
			foreach (var item in group.Value.EnumerateArray())
			{
				if (!HasOnly(item, "value1", "operation", "value2") ||
					!item.TryGetProperty("value2", out var literal))
				{
					return null;
				}

				var op = Text(item,
					"operation") switch
				{
					"equal" => "equals",
					"notEqual" => "notEquals",
					"larger" => "gt",
					"smaller" => "lt",
					"largerEqual" => "gte",
					"smallerEqual" => "lte",
					_ => null
				};
				if (Comparison(group.Name, op, Text(item, "value1"), literal, FilterFormat.Legacy) is not { } term)
				{
					return null;
				}
				terms.Add(term);
			}
		}

		var combinator = parameters.TryGetProperty("combineOperation", out _)
			? Text(parameters, "combineOperation") : "all";
		return Join(terms, combinator switch { "all" => "and", "any" => "or", _ => null });
	}

	internal static bool StrictOptions(JsonElement parameters)
	{
		if (parameters.TryGetProperty("looseTypeValidation", out var loose) && loose.ValueKind != JsonValueKind.False)
		{
			return false;
		}
		return !parameters.TryGetProperty("options", out var options) ||
			(HasOnly(options, "ignoreCase", "looseTypeValidation") &&
			 options.EnumerateObject().All(p => p.Value.ValueKind == JsonValueKind.False));
	}

	internal static string? ModernFilter(JsonElement filter)
	{
		if (!HasOnly(filter, "conditions", "combinator", "options") ||
			!filter.TryGetProperty("conditions", out var conditions) || conditions.ValueKind != JsonValueKind.Array)
		{
			return null;
		}
		if (filter.TryGetProperty("options", out var options) &&
			(!HasOnly(options, "caseSensitive", "typeValidation", "version", "leftValue") ||
			(options.TryGetProperty("caseSensitive", out var sensitive) && sensitive.ValueKind != JsonValueKind.True) ||
			(options.TryGetProperty("typeValidation", out _) && Text(options, "typeValidation") != "strict") ||
			(options.TryGetProperty("leftValue", out _) && Text(options, "leftValue") is not { Length: 0 }) ||
			(options.TryGetProperty("version", out var v) && (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var n) || n is < 1 or > 2))))
		{
			return null;
		}

		var terms = new List<string>();
		foreach (var item in conditions.EnumerateArray())
		{
			if (!HasOnly(item, "id", "leftValue", "rightValue", "operator") ||
				!item.TryGetProperty("operator", out var op) || !HasOnly(op, "type", "operation") ||
				!item.TryGetProperty("rightValue", out var right) ||
				Comparison(Text(op, "type"), Text(op, "operation"), Text(item, "leftValue"), right, FilterFormat.Strict) is not { } term)
			{
				return null;
			}
			terms.Add(term);
		}
		return Join(terms, Text(filter, "combinator"));
	}

	private static string? Join(List<string> terms, string? combinator) =>
		terms.Count == 0 ? null : combinator switch
		{
			"and" => string.Join(" && ", terms),
			"or" => string.Join(" || ", terms),
			_ => null
		};

	private enum FilterFormat { Legacy, Strict }

	private static string? Comparison(string? type, string? operation, string? reference, JsonElement literal, FilterFormat format)
	{
		if (reference is null || PathExpression().Match(reference) is not { Success: true } match)
		{
			return null;
		}
		var fields = FieldName().Matches(match.Groups["path"].Value).Select(m => m.Value).ToArray();
		if (fields.Any(f => f is "__proto__" or "prototype" or "constructor"))
		{
			return null;
		}
		var operand = ReadPath(fields);
		var op = operation switch
		{
			"equals" => "===",
			"notEquals" => "!==",
			"gt" when type == "number" => ">",
			"lt" when type == "number" => "<",
			"gte" when type == "number" => ">=",
			"lte" when type == "number" => "<=",
			_ => null
		};
		var value = (type, literal.ValueKind) switch
		{
			("string", JsonValueKind.String) when !literal.GetString()!.StartsWith('=', StringComparison.Ordinal) => Quote(literal.GetString()!),
			("boolean", JsonValueKind.True) => "true",
			("boolean", JsonValueKind.False) => "false",
			("number", JsonValueKind.Number) when literal.TryGetDouble(out var number) && double.IsFinite(number) =>
				number.ToString("R", CultureInfo.InvariantCulture),
			_ => null
		};
		if (op is null || value is null)
		{
			return null;
		}
		if (format == FilterFormat.Legacy)
		{
			return $"({operand} {op} {value})";
		}

		var left = type == "string" ? "(v ?? '')" : "v";
		return $"(function(v){{if(v != null && typeof v !== '{type}'){{throw 'Invalid filter value type';}}return {left} {op} {value};}})({operand})";
	}

	// Persistent process variables deserialize nested objects as JsonElement. Jint exposes
	// those as CLR values, while variables supplied directly can be ordinary JS objects.
	private static string ReadPath(string[] fields)
	{
		var root = $"this?.[{Quote(fields[0])}]";
		if (fields.Length == 1)
		{
			return root;
		}
		const string readField = "function(o,k){if(o == null)return void 0;" +
			"if(typeof o.GetRawText !== 'function' || typeof o.GetProperty !== 'function')return o[k];" +
			"try{return (function(p){switch(p.ValueKind){case 3:return p.GetString();case 4:return p.GetDouble();" +
			"case 5:return true;case 6:return false;case 7:return null;default:return p;}})(o.GetProperty(k));}" +
			"catch(e){return void 0;}}";
		var path = string.Join(",", fields.Skip(1).Select(Quote));
		return $"[{path}].reduce({readField},{root})";
	}

	// Escape data before the runtime's legacy operator normalization can rewrite literal text.
	private static string Quote(string value)
	{
		if (value.All(char.IsAsciiLetterOrDigit) &&
			!string.Equals(value, "and", StringComparison.OrdinalIgnoreCase) &&
			!string.Equals(value, "or", StringComparison.OrdinalIgnoreCase))
		{
			return JsonSerializer.Serialize(value);
		}
		var result = new StringBuilder("\"");
		foreach (var c in value)
		{
			result.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
		}
		return result.Append('"').ToString();
	}

	internal static bool HasOnly(JsonElement element, params string[] names) =>
		element.ValueKind == JsonValueKind.Object && element.EnumerateObject().All(p => names.Contains(p.Name, StringComparer.Ordinal));

	internal static string? Text(JsonElement element, string property) =>
		element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
			? value.GetString() : null;
}
