using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

public sealed partial class AiModelRegistryStudioTests
{
	[Fact]
	public Task LocalProbeDisplaysItsTimeAndPersistsTheProviderResult() => WithPageAsync(async page =>
	{
		var name = Unique("Lokale Prüfung");
		var model = $"probe-{Guid.NewGuid():N}";
		await RegisterAsync(page, name, model);
		var row = Row(page, name);
		await Assertions.Expect(row).ToContainTextAsync("Lokal · Server");
		await Assertions.Expect(row).ToContainTextAsync("Noch nicht getestet");
		var before = fixture.RequestedModels.Length;
		await ActivateAsync(row.GetByTestId("ai-model-test"));
		await Assertions.Expect(Registry(page).GetByRole(AriaRole.Status)).ToContainTextAsync("Erfolgreich");
		await Assertions.Expect(row.Locator("time[datetime]")).ToBeVisibleAsync();
		Assert.Contains(model, fixture.RequestedModels.Skip(before), StringComparer.Ordinal);
		await page.ReloadAsync();
		await Assertions.Expect(row).ToContainTextAsync("Erfolgreich");
	});

	[Fact]
	public Task LocalConnectionCanBeRenamedDisabledAndEnabled() => WithPageAsync(async page =>
	{
		var original = Unique("Umbenennen");
		var renamed = Unique("Neuer Name");
		var id = await RegisterAsync(page, original, "lokal");
		await ActivateAsync(Row(page, original).GetByTestId("ai-model-edit"));
		await Editor(page).GetByTestId("ai-model-name").FillAsync(renamed);
		await ActivateAsync(Editor(page).GetByTestId("ai-model-save"));
		var row = Row(page, renamed);
		await Assertions.Expect(row).ToHaveAttributeAsync("data-id", id.ToString("D"));
		await Assertions.Expect(Row(page, original)).ToHaveCountAsync(0);
		await ActivateAsync(row.GetByTestId("ai-model-toggle"));
		await Assertions.Expect(row.GetByTestId("ai-model-test")).ToBeDisabledAsync();
		await Assertions.Expect(row.GetByRole(AriaRole.Cell, new() { Name = "Aus", Exact = true })).ToBeVisibleAsync();
		await ActivateAsync(row.GetByTestId("ai-model-toggle"));
		await Assertions.Expect(row.GetByTestId("ai-model-test")).ToBeEnabledAsync();
		await Assertions.Expect(row.GetByRole(AriaRole.Cell, new() { Name = "Aktiv", Exact = true })).ToBeVisibleAsync();
	});

	[Fact]
	public Task UnassignedConnectionCanBeDeletedByKeyboard() => WithPageAsync(async page =>
	{
		var name = Unique("Entfernen");
		await RegisterAsync(page, name, "temporär");
		var row = Row(page, name);
		await ActivateAsync(row.GetByTestId("ai-model-delete"));
		await Assertions.Expect(row).ToHaveCountAsync(0);
		await page.ReloadAsync();
		await Assertions.Expect(Registry(page).GetByTestId("ai-model-add")).ToBeEnabledAsync();
		await Assertions.Expect(row).ToHaveCountAsync(0);
	});

	[Fact]
	public Task CloudAuthenticationFailureShowsGermanStatusAndHidesThePastedKey() => WithPageAsync(async page =>
	{
		var name = Unique("Cloud-Prüfung");
		var key = Guid.NewGuid().ToString("N");
		fixture.ExpectPastedKey(key);
		var id = await RegisterAsync(page, name, "cloudmodell", "openai", key);
		Assert.True(fixture.DidReceiveExpectedKey, "Die API hat den eingefügten Schlüssel nicht in bereinigter Form erhalten.");
		var row = Row(page, name);
		await Assertions.Expect(row).ToContainTextAsync("Schlüssel gesetzt");
		await AssertKeyAbsentAsync(page, key);
		await fixture.RejectCloudProbeAsync(id);
		var before = fixture.AuthenticationProbeCount;
		await ActivateAsync(row.GetByTestId("ai-model-test"));
		await Assertions.Expect(Registry(page).GetByRole(AriaRole.Status)).ToContainTextAsync("Zugangsdaten abgewiesen");
		Assert.Equal(before + 1, fixture.AuthenticationProbeCount);
		await AssertKeyAbsentAsync(page, key);
	});

	[Fact]
	public Task ReplacingAKeyKeepsBothSecretsOutOfTheReopenedEditor() => WithPageAsync(async page =>
	{
		var name = Unique("Schlüsseltausch");
		var previous = Guid.NewGuid().ToString("N");
		var replacement = Guid.NewGuid().ToString("N");
		await RegisterAsync(page, name, "cloudmodell", "compatible", previous);
		var row = Row(page, name);
		await ActivateAsync(row.GetByTestId("ai-model-key"));
		var editor = Editor(page);
		await AssertKeyFieldEmptyAsync(editor);
		await AssertKeyAbsentAsync(page, previous);
		fixture.ExpectPastedKey(replacement);
		await EnterMaskedKeyAsync(editor, replacement);
		await ActivateAsync(editor.GetByTestId("ai-model-save"));
		await Assertions.Expect(editor).ToHaveCountAsync(0);
		Assert.True(fixture.DidReceiveExpectedKey, "Die API hat den Ersatzschlüssel nicht in bereinigter Form erhalten.");
		await AssertKeyAbsentAsync(page, previous);
		await AssertKeyAbsentAsync(page, replacement);
		await page.ReloadAsync();
		await Assertions.Expect(row).ToContainTextAsync("Schlüssel gesetzt");
		await ActivateAsync(row.GetByTestId("ai-model-edit"));
		await AssertKeyFieldEmptyAsync(editor);
		await AssertKeyAbsentAsync(page, previous);
		await AssertKeyAbsentAsync(page, replacement);
		await ActivateAsync(editor.GetByTestId("ai-model-cancel"));
	});
}
