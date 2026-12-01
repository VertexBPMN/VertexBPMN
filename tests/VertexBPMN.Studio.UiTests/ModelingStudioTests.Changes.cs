using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

public sealed partial class ModelingStudioTests
{
	[Fact]
	public Task LanguageChangeShowsDiffAndOnlySavesAfterConfirmation() => WithPageAsync(async page =>
	{
		await GenerateAsync(page, "Rechnungsfreigabe");
		await Button(page, "Modell analysieren").ClickAsync();
		await Assertions.Expect(page.GetByText("Keine Befunde.")).ToBeVisibleAsync();
		var instruction = page.GetByLabel("Änderungswunsch");
		await instruction.FillAsync("Prüfung ergänzen");
		await Button(page, "Änderung vorschlagen").ClickAsync();
		await Assertions.Expect(page.GetByText("Aufgabe Zusatzprüfung (second) in invoice ergänzen")).ToBeVisibleAsync();
		await Button(page, "Vorschlag verwerfen").ClickAsync();
		await Assertions.Expect(Button(page, "Änderung bestätigen")).ToHaveCountAsync(0);
		await instruction.FillAsync("Grenze erhöhen");
		await Button(page, "Änderung vorschlagen").ClickAsync();
		await Assertions.Expect(page.GetByText("Bedingung für review setzen: amount > 5000")).ToBeVisibleAsync();
		await Assertions.Expect(page.GetByText("Revision 1", new() { Exact = true })).ToBeVisibleAsync();
		await Button(page, "Änderung bestätigen").ClickAsync();
		await Assertions.Expect(page.GetByText("Revision 2", new() { Exact = true })).ToBeVisibleAsync();
		await page.ReloadAsync();
		await Assertions.Expect(page.GetByText("Revision 2", new() { Exact = true })).ToBeVisibleAsync();
	});

	[Fact]
	public Task AnalysisShowsUnboundServiceAndInvalidChangeCannotBeConfirmed() => WithPageAsync(async page =>
	{
		await GenerateAsync(page, "Serviceaufgabe");
		await Button(page, "Modell analysieren").ClickAsync();
		await Assertions.Expect(page.GetByText("check · Eine Fehlerbehandlung für die Serviceaufgabe vorsehen.")).ToBeVisibleAsync();
		await page.GetByLabel("Änderungswunsch").FillAsync("Unbekannte Aktion");
		await Button(page, "Änderung vorschlagen").ClickAsync();
		await Assertions.Expect(page.GetByText("Für diesen Änderungswunsch liegen keine gültigen Modelloperationen vor.")).ToBeVisibleAsync();
		await Assertions.Expect(Button(page, "Änderung bestätigen")).ToHaveCountAsync(0);
	});
}
