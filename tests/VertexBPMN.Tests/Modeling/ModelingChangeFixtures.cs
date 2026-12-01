using System.Text.Json;

namespace VertexBPMN.Tests.Modeling;

internal static class ModelingChangeFixtures
{
	internal const string Invoice = """
		<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:changes">
		 <process id="invoice" isExecutable="true"><startEvent id="s"/><exclusiveGateway id="g" default="low"/><userTask id="review"/><endEvent id="e"/>
		 <sequenceFlow id="entry" sourceRef="s" targetRef="g"/><sequenceFlow id="high" sourceRef="g" targetRef="review"><conditionExpression>amount &gt; 1000</conditionExpression></sequenceFlow>
		 <sequenceFlow id="low" sourceRef="g" targetRef="e"/><sequenceFlow id="done" sourceRef="review" targetRef="e"/></process></definitions>
		""";

	internal static readonly JsonElement Changes = Load("changes-v1");
	internal static JsonElement Load(string name)
	{
		using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "TestData", "Modeling", name + ".json"));
		using var document = JsonDocument.Parse(file);
		return document.RootElement.Clone();
	}

	internal static string Response(string instruction)
	{
		foreach (var item in Changes.EnumerateArray())
		{
			if (item.GetProperty("instruction").GetString() == instruction)
			{
				return item.GetProperty("operations").GetRawText();
			}
		}
		return instruction switch
		{
			"Unbekannter Fluss" => """[{"kind":"UpdateCondition","elementId":"absent","expression":"true"}]""",
			"Unbekannter Prozess" => """[{"kind":"AddTask","elementId":"extra","processId":"absent","name":"Zusatz"}]""",
			"Unbekanntes Ziel" => """[{"kind":"ConnectElements","elementId":"extra","sourceId":"s","targetId":"absent"}]""",
			"Unbekannte Quelle" => """[{"kind":"ConnectElements","elementId":"extra","sourceId":"absent","targetId":"e"}]""",
			"Unzulässige Bedingung" => """[{"kind":"UpdateCondition","elementId":"high","expression":"amount + 1"}]""",
			"Doppeltes Feld" => """[{"kind":"UpdateCondition","elementId":"high","elementId":"low","expression":"false"}]""",
			"Zusätzliches Feld" => """[{"kind":"UpdateCondition","elementId":"high","expression":"true","extra":true}]""",
			"Fehlendes Feld" => """[{"kind":"AddTask","elementId":"x"}]""",
			"Providerfehler" => throw new VertexBPMN.Application.Modeling.ModelingProviderException(),
			_ => "[]"
		};
	}
}
