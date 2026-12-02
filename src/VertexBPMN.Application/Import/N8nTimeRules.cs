using System.Globalization;
using System.Text.Json;
using System.Xml;

namespace VertexBPMN.Application.Import;

internal static class N8nTimeRules
{
	internal static string? WaitDuration(JsonElement parameters, decimal? version)
	{
		if (version is not (null or 1 or 1.1m) || !N8nConditionTranslator.HasOnly(parameters, "resume", "unit", "amount") ||
			(parameters.TryGetProperty("resume", out _) && N8nConditionTranslator.Text(parameters, "resume") != "timeInterval"))
		{
			return null;
		}
		// n8n changed the default from one hour in V1 to five seconds in V1.1.
		if (version is null && (!parameters.TryGetProperty("unit", out _) || !parameters.TryGetProperty("amount", out _)))
		{
			return null;
		}
		return Duration(parameters, "amount", version == 1 ? 1 : 5, version == 1 ? "hours" : "seconds");
	}

	private static string? Duration(JsonElement parameters, string amountProperty, decimal defaultAmount, string defaultUnit)
	{
		var amount = defaultAmount;
		if (parameters.TryGetProperty(amountProperty, out var raw) &&
			(raw.ValueKind != JsonValueKind.Number || !raw.TryGetDecimal(out amount)))
		{
			return null;
		}
		var unit = parameters.TryGetProperty("unit", out _) ? N8nConditionTranslator.Text(parameters, "unit") : defaultUnit;
		var multiplier = unit switch { "seconds" => 1m, "minutes" => 60m, "hours" => 3600m, "days" => 86400m, _ => 0m };
		if (multiplier == 0 || amount < 0 || amount > (decimal)TimeSpan.MaxValue.TotalSeconds / multiplier)
		{
			return null;
		}
		var milliseconds = amount * multiplier * 1000m;
		if (milliseconds != decimal.Truncate(milliseconds) || milliseconds > int.MaxValue * 1000L)
		{
			return null;
		}
		return XmlConvert.ToString(TimeSpan.FromTicks((long)milliseconds * TimeSpan.TicksPerMillisecond));
	}

	internal static string? ScheduleCycle(string type, JsonElement parameters)
	{
		if (type == "n8n-nodes-base.interval" && N8nConditionTranslator.HasOnly(parameters, "unit", "interval") &&
			Duration(parameters, "interval", 1, "seconds") is { } duration && duration != "PT0S")
		{
			return "R/" + duration;
		}
		return null;
	}

	internal static string DescribeSchedule(JsonElement parameters)
	{
		// Only known scheduling fields are rendered. Expression bodies and arbitrary strings are private.
		var values = new List<string>();
		Describe(parameters, values);
		return values.Count == 0 ? "(defaults or unmapped fields)" : string.Join(", ", values);
	}

	private static void Describe(JsonElement element, List<string> values)
	{
		if (element.ValueKind != JsonValueKind.Object)
		{
			return;
		}
		foreach (var property in element.EnumerateObject())
		{
			var value = property.Value;
			switch (property.Name)
			{
				case "triggerTimes" or "rule":
					Describe(value, values);
					break;
				case "item" or "interval" when value.ValueKind == JsonValueKind.Array:
					foreach (var item in value.EnumerateArray())
					{
						var fields = new List<string>();
						Describe(item, fields);
						values.Add("[" + string.Join(", ", fields) + "]");
					}
					break;
				case "triggerAtDay" when value.ValueKind == JsonValueKind.Array:
					values.Add(property.Name + "=" + string.Join(",", value.EnumerateArray().Select(Numeric)));
					break;
				case "interval" or "secondsInterval" or "minutesInterval" or "hoursInterval" or "daysInterval" or
					"weeksInterval" or "monthsInterval" or "triggerAtDayOfMonth" or "triggerAtHour" or "triggerAtMinute" or
					"hour" or "minute" or "second" or "dayOfMonth" or "weekday" or "value":
					values.Add(property.Name + "=" + Numeric(value));
					break;
				case "field" or "unit" or "mode":
					var text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
					values.Add(property.Name + "=" + (text is "seconds" or "minutes" or "hours" or "days" or "weeks" or "months" or
						"cronExpression" or "custom" or "everyMinute" or "everyHour" or "everyDay" or "everyWeek" or "everyMonth" or
						"everyX" or "minute" or "hour" ? text : "(unmapped)"));
					break;
				case "expression" or "cronExpression":
					var cron = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
					values.Add(property.Name + "=" + (cron is { Length: > 0 and <= 128 } && cron.All(c => char.IsAsciiDigit(c) || "* /,-?".Contains(c, StringComparison.Ordinal))
						? cron : "(unmapped)"));
					break;
			}
		}
	}

	private static string Numeric(JsonElement value) =>
		value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number.ToString(CultureInfo.InvariantCulture) : "(unmapped)";
}
