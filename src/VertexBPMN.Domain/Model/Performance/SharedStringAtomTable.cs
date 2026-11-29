using System.Collections.Frozen;

namespace VertexBPMN.Engine.Performance;

/// <summary>Shares frequently repeated BPMN terms and identifiers across parsers.</summary>
public static class SharedStringAtomTable
{
	private const int MaximumDynamicEntries = 4096;
	private const int MaximumStringLength = 200;
	private static readonly Lock DynamicLock = new();
	private static readonly HashSet<string> DynamicAtoms = new(StringComparer.Ordinal);

	[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S5332", Justification = "The HTTP strings are XML namespace identifiers.")]
	private static readonly FrozenSet<string> CommonAtoms =
	[
		with(StringComparer.Ordinal),
		// Element types
		"startEvent", "endEvent", "userTask", "serviceTask", "scriptTask", "manualTask",
		"receiveTask", "sendTask", "businessRuleTask", "callActivity", "subProcess",
		"exclusiveGateway", "parallelGateway", "inclusiveGateway", "eventBasedGateway",
		"complexGateway", "sequenceFlow", "messageFlow", "association",
		"intermediateCatchEvent", "intermediateThrowEvent", "boundaryEvent",

		// Common attribute names
		"id", "name", "sourceRef", "targetRef", "processRef", "attachedToRef",
		"default", "isSequential", "cancelActivity", "scriptFormat", "resultVariable",

		// Common attribute values
		"true", "false", "javascript", "groovy", "python", "juel",

		// Namespace URIs (most common)
		"http://www.omg.org/spec/BPMN/20100524/MODEL",
		"http://camunda.org/schema/1.0/bpmn",
		"http://zeebe.io/schema/zeebe/1.0",
		"http://flowable.org/bpmn",
		"http://activiti.org/bpmn",

		// Common prefixes
		"bpmn", "camunda", "zeebe", "flowable", "activiti",

		// Event definition types
		"messageEventDefinition", "timerEventDefinition", "signalEventDefinition",
		"errorEventDefinition", "escalationEventDefinition", "conditionalEventDefinition",
		"cancelEventDefinition", "compensateEventDefinition", "terminateEventDefinition",
		"linkEventDefinition"
	];

	/// <summary>Reuses a matching entry. New identifiers above the limit remain owned by their model.</summary>
	public static string Intern(string value)
	{
		if (string.IsNullOrEmpty(value) || value.Length > MaximumStringLength)
		{
			return value;
		}
		if (CommonAtoms.TryGetValue(value, out var common))
		{
			return common;
		}
		lock (DynamicLock)
		{
			if (DynamicAtoms.TryGetValue(value, out var existing))
			{
				return existing;
			}
			if (DynamicAtoms.Count < MaximumDynamicEntries)
			{
				DynamicAtoms.Add(value);
			}
			return value;
		}
	}

	/// <summary>Number of common terms and retained identifiers.</summary>
	public static int Count
	{
		get
		{
			lock (DynamicLock)
			{
				return CommonAtoms.Count + DynamicAtoms.Count;
			}
		}
	}

	/// <summary>Releases dynamic identifiers while preserving the BPMN vocabulary.</summary>
	public static void ClearDynamicEntries()
	{
		lock (DynamicLock)
		{
			DynamicAtoms.Clear();
		}
	}
}
