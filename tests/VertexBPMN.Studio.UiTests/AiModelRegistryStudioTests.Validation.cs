using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

public sealed partial class AiModelRegistryStudioTests
{
	[Fact]
	public Task InvalidEditorFieldsReportGermanErrorsAndClearTheMaskedKeyAsync() => WithPageAsync(async page =>
	{
		await ActivateAsync(Registry(page).GetByTestId("ai-model-add"));
		var editor = Editor(page);
		await ChooseAsync(editor.GetByTestId("ai-model-template"), "openai");
		var name = editor.GetByTestId("ai-model-name");
		var address = editor.GetByTestId("ai-model-base-url");
		var model = editor.GetByTestId("ai-model-model");
		var timeout = editor.GetByTestId("ai-model-timeout");
		var effort = editor.GetByTestId("ai-model-reasoning");
		await Assertions.Expect(effort).ToHaveValueAsync("medium");

		await name.FillAsync(string.Empty);
		await model.FillAsync(string.Empty);
		await ExpectInvalidAsync("Bitte Namen und Modellkennung eingeben.");
		await name.FillAsync(Unique("Validierung"));
		await address.FillAsync(string.Empty);
		await model.FillAsync("gpt-6.2-astra");
		await ExpectInvalidAsync("Bitte eine vollständige Basisadresse");
		await address.FillAsync(AiModelRegistryStudioFixture.CloudEndpoint.AbsoluteUri);
		await timeout.FillAsync("-1");
		await ExpectInvalidAsync("Das Zeitlimit muss eine positive ganze Zahl sein.");
		await timeout.FillAsync("5");
		await effort.FillAsync("unbekannt");
		await ExpectInvalidAsync("Für den Denkaufwand");
		await effort.FillAsync("medium");
		await ExpectInvalidAsync("Bitte einen API-Schlüssel ohne Leerzeichen eingeben.", "ungültig ");
		await ActivateAsync(editor.GetByTestId("ai-model-cancel"));
		await Assertions.Expect(editor).ToHaveCountAsync(0);

		async Task ExpectInvalidAsync(string message, string prefix = "")
		{
			var canary = prefix + Guid.NewGuid().ToString("N");
			await EnterMaskedKeyAsync(editor, canary);
			await ActivateAsync(editor.GetByTestId("ai-model-save"));
			await Assertions.Expect(editor).ToContainTextAsync(message);
			await Assertions.Expect(editor.GetByTestId("ai-model-api-key")).ToHaveValueAsync(string.Empty);
			await AssertKeyAbsentAsync(page, canary);
		}
	});

	[Fact]
	public Task DuplicateNameAndCloudAddressChangeCanBeCorrectedInTheOpenEditorAsync() => WithPageAsync(async page =>
	{
		var original = Unique("Bestehendes Modell");
		var key = Guid.NewGuid().ToString("N");
		await RegisterAsync(page, original, "fixture", "compatible", key);
		await ActivateAsync(Registry(page).GetByTestId("ai-model-add"));
		var editor = Editor(page);
		await editor.GetByTestId("ai-model-name").FillAsync(original);
		await editor.GetByTestId("ai-model-model").FillAsync("fixture");
		await editor.GetByTestId("ai-model-base-url").FillAsync(fixture.OllamaEndpoint.AbsoluteUri);
		var save = editor.GetByTestId("ai-model-save");
		await ActivateAsync(save);
		await Assertions.Expect(editor).ToContainTextAsync("Der Name ist bereits vergeben");
		var local = Unique("Eigener Name");
		await editor.GetByTestId("ai-model-name").FillAsync(local);
		await ActivateAsync(save);
		await Assertions.Expect(Row(page, local)).ToBeVisibleAsync();

		await ActivateAsync(Row(page, original).GetByTestId("ai-model-edit"));
		await AssertKeyAbsentAsync(page, key);
		var address = editor.GetByTestId("ai-model-base-url");
		var changed = new Uri(AiModelRegistryStudioFixture.CloudEndpoint, "andere-basis/").AbsoluteUri;
		await address.FillAsync(changed);
		await ActivateAsync(save);
		await Assertions.Expect(editor).ToContainTextAsync("Eine geänderte Cloud-Basisadresse erfordert einen neuen API-Schlüssel.");
		var replacementKey = Guid.NewGuid().ToString("N");
		await EnterMaskedKeyAsync(editor, replacementKey);
		await ActivateAsync(save);
		await Assertions.Expect(editor).ToHaveCountAsync(0);
		await AssertKeyAbsentAsync(page, replacementKey);
		await ActivateAsync(Row(page, original).GetByTestId("ai-model-edit"));
		await Assertions.Expect(address).ToHaveValueAsync(changed);
		await AssertKeyAbsentAsync(page, replacementKey);
	});

	[Fact]
	public Task ReopeningAfterAConcurrentEditLoadsTheCurrentVersionWithoutReloadingThePageAsync() => WithPageAsync(async page =>
	{
		var original = Unique("Gemeinsames Modell");
		var renamed = Unique("Änderung der zweiten Sitzung");
		await RegisterAsync(page, original, "fixture");
		await ActivateAsync(Row(page, original).GetByTestId("ai-model-edit"));
		var editor = Editor(page);
		var model = editor.GetByTestId("ai-model-model");
		await model.FillAsync("erste-sitzung");

		await WithPageAsync(async otherPage =>
		{
			await ActivateAsync(Row(otherPage, original).GetByTestId("ai-model-edit"));
			var otherEditor = Editor(otherPage);
			await otherEditor.GetByTestId("ai-model-name").FillAsync(renamed);
			await ActivateAsync(otherEditor.GetByTestId("ai-model-save"));
			await Assertions.Expect(Row(otherPage, renamed)).ToBeVisibleAsync();
		});

		await page.BringToFrontAsync();
		await ActivateAsync(editor.GetByTestId("ai-model-save"));
		await Assertions.Expect(editor).ToContainTextAsync("Bei einem Versionskonflikt schließen Sie das Formular und öffnen es erneut.");
		await ActivateAsync(editor.GetByTestId("ai-model-cancel"));
		await Assertions.Expect(editor).ToHaveCountAsync(0);
		var refreshed = Row(page, renamed);
		await ActivateAsync(refreshed.GetByTestId("ai-model-edit"));
		await Assertions.Expect(model).ToHaveValueAsync("fixture");
		await model.FillAsync("erste-sitzung");
		await ActivateAsync(editor.GetByTestId("ai-model-save"));
		await Assertions.Expect(editor).ToHaveCountAsync(0);
		await Assertions.Expect(refreshed).ToContainTextAsync("erste-sitzung");
	});
}
