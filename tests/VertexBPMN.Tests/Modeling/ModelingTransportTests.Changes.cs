using System.Net;
using System.Xml.Linq;
using VertexBPMN.Engine.Modeling;

namespace VertexBPMN.Tests.Modeling;

public sealed partial class ModelingTransportTests
{
	public static TheoryData<string> Changes => new(ModelingChangeFixtures.Changes.EnumerateArray().Select(c => c.GetProperty("instruction").GetString()!));
	public static TheoryData<string, string, string[]> Analyses => new(ModelingChangeFixtures.Load("analysis-v1").EnumerateArray()
		.Select(c => (c.GetProperty("name").GetString()!, c.GetProperty("xml").GetString()!, c.GetProperty("expected").EnumerateArray().Select(e => e.GetString()!).ToArray())));

	[Theory, MemberData(nameof(Changes))]
	public async Task LanguageChangeRequiresExplicitConfirmation(string instruction)
	{
		var sdk = host.Sdk();
		var original = await sdk.CreateModelingDraftAsync("Freigabegrenze", Token);
		var preview = await sdk.ProposeModelingChangeAsync(original.Id, 1, instruction, Token);
		var expected = ModelingChangeFixtures.Changes.EnumerateArray().Single(c => c.GetProperty("instruction").GetString() == instruction).GetProperty("operations");
		Assert.Equal(expected.EnumerateArray().Select(op => (op.GetProperty("kind").GetString(), op.GetProperty("elementId").GetString())),
			preview.Operations.Select(op => ((string?)op.Kind, (string?)op.ElementId)));
		Assert.NotEqual(original.BpmnXml, preview.Preview.BpmnXml, StringComparer.Ordinal);
		var before = await sdk.GetModelingDraftAsync(original.Id, Token);
		Assert.Equal((original.Revision, original.BpmnXml), (before.Revision, before.BpmnXml));
		var changed = await sdk.ConfirmModelingChangeAsync(original.Id, 1, preview.Confirmation, Token);
		Assert.Equal(("Draft", 2, preview.Preview.BpmnXml), (changed.State, changed.Revision, changed.BpmnXml));
		if (instruction.Contains("5.000", StringComparison.Ordinal))
		{
			Assert.Equal(["high"], preview.Preview.Changed);
			Assert.Equal("amount > 5000", XDocument.Parse(changed.BpmnXml!).Descendants().Single(e => e.Name.LocalName == "conditionExpression").Value);
		}
	}

	[Theory, MemberData(nameof(Analyses))]
	public void AnalysisFindsExactlyTheExpectedLocations(string name, string xml, string[] expected)
	{
		Assert.NotEmpty(name);
		var findings = ProcessModelAnalysis.Analyze(xml, new(), Token);
		Assert.Equal(expected, findings.Select(f => $"{f.Code}:{f.ElementId}").Order(StringComparer.Ordinal), StringComparer.Ordinal);
	}

	[Theory]
	[InlineData("Unbekannter Fluss", 422)]
	[InlineData("Unbekannter Prozess", 422)]
	[InlineData("Unbekanntes Ziel", 422)]
	[InlineData("Unbekannte Quelle", 422)]
	[InlineData("Doppeltes Feld", 422)]
	[InlineData("Zusätzliches Feld", 422)]
	[InlineData("Fehlendes Feld", 422)]
	[InlineData("Unzulässige Bedingung", 422)]
	[InlineData("Keine Operation", 422)]
	[InlineData("Providerfehler", 503)]
	[InlineData("", 400)]
	public async Task InvalidChangeCannotWrite(string instruction, int status)
	{
		var sdk = host.Sdk();
		var draft = await sdk.CreateModelingDraftAsync("Freigabegrenze", Token);
		var error = await Assert.ThrowsAsync<HttpRequestException>(() => sdk.ProposeModelingChangeAsync(draft.Id, 1, instruction, Token));
		Assert.Equal((HttpStatusCode)status, error.StatusCode);
		var actual = await sdk.GetModelingDraftAsync(draft.Id, Token);
		Assert.Equal((1, draft.BpmnXml), (actual.Revision, actual.BpmnXml));
	}

	[Fact]
	public async Task ConfirmationIsBoundToAuthorTenantRevisionAndDraft()
	{
		var sdk = host.Sdk();
		var draft = await sdk.CreateModelingDraftAsync("Freigabegrenze", Token);
		var other = await sdk.CreateModelingDraftAsync("Serviceaufgabe", Token);
		Assert.Equal("ANALYSIS-SERVICE-ERROR", Assert.Single(await host.Sdk("ReadOnly").AnalyzeModelingDraftAsync(other.Id, Token)).Code);
		var proposal = await sdk.ProposeModelingChangeAsync(draft.Id, 1, Changes.First().Data, Token);
		var confirmation = proposal.Confirmation;
		await Denied(sdk.ConfirmModelingChangeAsync(other.Id, 1, confirmation, Token), HttpStatusCode.BadRequest);
		await Denied(host.Sdk(subject: "other").ConfirmModelingChangeAsync(draft.Id, 1, confirmation, Token), HttpStatusCode.BadRequest);
		await Denied(host.Sdk(tenant: "other").ConfirmModelingChangeAsync(draft.Id, 1, confirmation, Token), HttpStatusCode.NotFound);
		await Denied(host.Sdk("ReadOnly").ConfirmModelingChangeAsync(draft.Id, 1, confirmation, Token), HttpStatusCode.Forbidden);
		await Denied(sdk.ConfirmModelingChangeAsync(draft.Id, 1, "invalid", Token), HttpStatusCode.BadRequest);
		await sdk.RequestModelingApprovalAsync(draft.Id, 1, Token);
		await Denied(sdk.ConfirmModelingChangeAsync(draft.Id, 1, confirmation, Token), HttpStatusCode.Conflict);
		await Denied(sdk.ProposeModelingChangeAsync(draft.Id, 2, "Zusatz", Token), HttpStatusCode.Conflict);
	}

	private static async Task Denied(Task request, HttpStatusCode expected)
	{
		var exception = await Assert.ThrowsAsync<HttpRequestException>(() => request);
		Assert.Equal(expected, exception.StatusCode);
	}
}
