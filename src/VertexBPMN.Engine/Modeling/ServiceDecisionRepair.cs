using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml;
using VertexBPMN.Domain.Model.Bpmn;

namespace VertexBPMN.Engine.Modeling;

internal static partial class ServiceDecisionRepair
{
	private static readonly JsonSerializerOptions PlanJson = new(JsonSerializerDefaults.Web)
	{
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		AllowDuplicateProperties = false
	};

	internal static bool HasNumericCriterion(string description) => NumericCriterion().IsMatch(description);

	internal static string? ToBpmn(string json, string description, ModelingXmlLimits limits)
	{
		if (json.Length > limits.MaxBytes || Encoding.UTF8.GetByteCount(json) > limits.MaxBytes)
		{
			return null;
		}
		try
		{
			var plan = JsonSerializer.Deserialize<ServicePlan>(json, PlanJson);
			if (plan is not { Before: not null, Positive.Length: > 0, Negative.Length: > 0, Threshold: { } threshold } ||
				!SourceContainsComparison(description, plan.Operator, threshold) || !VariableName().IsMatch(plan.Variable ?? string.Empty))
			{
				return null;
			}
			var complement = plan.Operator switch { ">=" => "<", ">" => "<=", "<=" => ">", "<" => ">=", _ => null };
			if (complement is null || plan.Before.Length + plan.Positive.Length + plan.Negative.Length > limits.MaxElements)
			{
				return null;
			}
			var names = plan.Before.Concat(plan.Positive).Concat(plan.Negative).Append(plan.Question)
				.Append(plan.Start).Append(plan.EndPositive).Append(plan.EndNegative);
			if (names.Any(string.IsNullOrWhiteSpace))
			{
				return null;
			}
			var condition = string.Create(CultureInfo.InvariantCulture, $"{plan.Variable} {plan.Operator} {threshold}");
			var alternative = string.Create(CultureInfo.InvariantCulture, $"{plan.Variable} {complement} {threshold}");
			var decision = new BinaryDecisionRepair.DecisionPlan(plan.Before, plan.Question!, condition, plan.Positive, plan.Negative, []);
			var labels = new BinaryDecisionRepair.ServiceDecisionLabels(plan.Start!, plan.EndPositive!, plan.EndNegative!, condition, alternative);
			return BinaryDecisionRepair.BuildProcess(decision, labels);
		}
		catch (Exception error) when (error is JsonException or XmlException or ArgumentException)
		{
			return null;
		}
	}

	private static bool SourceContainsComparison(string description, string? comparison, decimal threshold)
	{
		var found = false;
		foreach (var groups in NumericCriterion().Matches(description).Select(match => match.Groups))
		{
			if (!decimal.TryParse(groups["value"].Value.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
				CultureInfo.InvariantCulture, out var value) || value != threshold)
			{
				return false;
			}
			var sourceOperator = groups["comparison"].Value.ToUpperInvariant() switch
			{
				">=" or "≥" or "AB" or "MINDESTENS" or "AT LEAST" => ">=",
				"<=" or "≤" or "HÖCHSTENS" or "AT MOST" => "<=",
				">" or "ÜBER" or "ABOVE" or "OVER" => ">",
				_ => "<"
			};
			if (sourceOperator == comparison)
			{
				found = true;
			}
			else if ((comparison, sourceOperator) is not ((">=", "<") or ("<", ">=") or ("<=", ">") or (">", "<=")))
			{
				return false;
			}
		}
		return found;
	}

	[GeneratedRegex(@"(?<comparison>>=|<=|>|<|≥|≤|\b(?:ab|unter|über|mindestens|höchstens|at least|at most|below|above|under|over)\b)\s*(?<value>-?[0-9]+(?:[.,][0-9]+)?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
	private static partial Regex NumericCriterion();

	[GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]{0,63}\z", RegexOptions.CultureInvariant, 100)]
	private static partial Regex VariableName();

	private sealed record ServicePlan(string? Start, string[]? Before, string? Question, string? Variable,
		string? Operator, decimal? Threshold, string[]? Positive, string[]? Negative, string? EndPositive, string? EndNegative);
}
