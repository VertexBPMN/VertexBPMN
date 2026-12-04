using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

public sealed partial class AiModelRegistryStudioTests
{
	private static readonly string[] Features = [Generate, "modeling.change", "chat.routing"];
	private static readonly string[] DraftNodes = ["start", "check", "approve", "pay", "end"];
	private static ILocator Selection(IPage page, string feature = Generate) => Binding(page, feature).GetByTestId("ai-model-binding-select");
	private static ILocator ApplyBinding(IPage page, string feature = Generate) => Binding(page, feature).GetByTestId("ai-model-binding-apply");
	private static ILocator Consent(IPage page) => page.GetByTestId("ai-model-consent");

	[Fact]
	public Task CancelledCloudConsentPreservesTheExistingAssignmentUntilConfirmation() => WithPageAsync(async page =>
	{
		var local = await RegisterAsync(page, Unique("Lokale Zuordnung"), "lokal");
		var cloud = await RegisterAsync(page, Unique("Cloud-Zuordnung"), "cloud-a", "compatible", Guid.NewGuid().ToString("N"));
		var select = Selection(page);
		await ApplyLocalChoiceAsync(page, local.ToString("D"));
		await StageBindingAsync(page, Generate, cloud.ToString("D"));
		await page.ReloadAsync();
		await Assertions.Expect(select).ToHaveValueAsync(local.ToString("D"));
		await StageBindingAsync(page, Generate, cloud.ToString("D"));
		await ActivateAsync(ApplyBinding(page));
		var dialog = Consent(page);
		await Assertions.Expect(dialog).ToContainTextAsync(AiModelRegistryStudioFixture.CloudEndpoint.AbsoluteUri);
		await Assertions.Expect(dialog).ToContainTextAsync("cloud-a");
		await Assertions.Expect(dialog.GetByRole(AriaRole.Listitem)).ToHaveTextAsync(["Beschreibungstext", "Entwurf und Diagnosen bei Reparaturen"]);
		await ActivateAsync(dialog.GetByTestId("ai-model-consent-cancel"));
		await Assertions.Expect(select).ToHaveValueAsync(local.ToString("D"));
		await page.ReloadAsync();
		await Assertions.Expect(select).ToHaveValueAsync(local.ToString("D"));
		await AssignCloudAsync(page, cloud, Generate);
		await page.ReloadAsync();
		await Assertions.Expect(select).ToHaveValueAsync(cloud.ToString("D"));
		await Assertions.Expect(Binding(page)).ToContainTextAsync("Einwilligung vom");
	});

	[Fact]
	public Task RevokingAndRenewingConsentChangesTheVisibleBindingState() => WithPageAsync(async page =>
	{
		var cloud = await RegisterAsync(page, Unique("Einwilligung"), "cloud-b", "compatible", Guid.NewGuid().ToString("N"));
		const string feature = "modeling.change";
		await AssignCloudAsync(page, cloud, feature);
		var binding = Binding(page, feature);
		await ActivateAsync(binding.GetByTestId("ai-model-revoke"));
		await Assertions.Expect(binding.GetByText("Gesperrt", new() { Exact = true })).ToBeVisibleAsync();
		await ActivateAsync(binding.GetByTestId("ai-model-consent-renew"));
		await Assertions.Expect(Consent(page).GetByRole(AriaRole.Listitem)).ToHaveTextAsync(["Prozessmodell", "Änderungsanweisung"]);
		await ActivateAsync(Consent(page).GetByTestId("ai-model-consent-confirm"));
		await Assertions.Expect(binding.GetByTestId("ai-model-revoke")).ToBeEnabledAsync();
		await Assertions.Expect(binding.GetByText("Gesperrt", new() { Exact = true })).ToHaveCountAsync(0);
	});

	[Fact]
	public Task LocalOnlyVisiblyLocksEveryCloudAssignmentAndDisablesCloudProbes() => WithPageAsync(async page =>
	{
		var name = Unique("Lokaler Modus");
		var cloud = await RegisterAsync(page, name, "cloud-c", "compatible", Guid.NewGuid().ToString("N"));
		foreach (var feature in Features)
		{
			await AssignCloudAsync(page, cloud, feature);
		}
		var localOnly = Registry(page).GetByTestId("ai-model-local-only");
		await CheckAsync(localOnly);
		try
		{
			await Assertions.Expect(Row(page, name).GetByTestId("ai-model-test")).ToBeDisabledAsync();
			await page.ReloadAsync();
			await Assertions.Expect(localOnly).ToBeCheckedAsync();
			foreach (var feature in Features)
			{
				await Assertions.Expect(Binding(page, feature).GetByText("Gesperrt", new() { Exact = true })).ToBeVisibleAsync();
				var option = Selection(page, feature).Locator($"option[value='{cloud:D}']");
				await Assertions.Expect(option).ToBeDisabledAsync();
				await Assertions.Expect(option).ToContainTextAsync("Cloud gesperrt");
			}
		}
		finally
		{
			if (await localOnly.IsCheckedAsync())
			{
				await CheckAsync(localOnly);
				await Assertions.Expect(Row(page, name).GetByTestId("ai-model-test")).ToBeEnabledAsync();
			}
		}
	});

	[Fact]
	public Task OnlyAnUnboundConnectionCanBeRemoved() => WithPageAsync(async page =>
	{
		var name = Unique("Gebundene Verbindung");
		var connection = await RegisterAsync(page, name, "lokal");
		await ApplyLocalChoiceAsync(page, connection.ToString("D"));
		var row = Row(page, name);
		await ActivateAsync(row.GetByTestId("ai-model-delete"));
		await Assertions.Expect(Registry(page).GetByRole(AriaRole.Alert)).ToContainTextAsync("bestehende Modellzuordnungen");
		await Assertions.Expect(row).ToBeVisibleAsync();
		await ApplyLocalChoiceAsync(page, string.Empty);
		await ActivateAsync(row.GetByTestId("ai-model-delete"));
		await Assertions.Expect(row).ToHaveCountAsync(0);
	});

	[Fact]
	public Task AssignedModelGeneratesFiveVisibleBpmnNodesInStudio() => WithPageAsync(async page =>
	{
		var model = $"rechnung-{Guid.NewGuid():N}";
		var name = Unique("Entwurfsmodell");
		var connection = await RegisterAsync(page, name, model);
		await ActivateAsync(Row(page, name).GetByTestId("ai-model-test"));
		await Assertions.Expect(Row(page, name)).ToContainTextAsync("Erfolgreich");
		await ApplyLocalChoiceAsync(page, connection.ToString("D"));
		await page.ReloadAsync();
		await Assertions.Expect(Selection(page)).ToHaveValueAsync(connection.ToString("D"));
		var before = fixture.RequestedModels.Length;
		await page.GotoAsync(new Uri(fixture.Host.StudioBaseAddress, "ai-modeler").AbsoluteUri);
		await page.GetByLabel("Prozessbeschreibung").FillAsync("Rechnung prüfen, freigeben und die Zahlung anweisen.");
		await ActivateAsync(page.GetByRole(AriaRole.Button, new() { Name = "Generate", Exact = true }));
		await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Entwurf", Exact = true })).ToBeVisibleAsync();
		foreach (var node in DraftNodes)
		{
			await Assertions.Expect(page.Locator($"[data-testid=bpmn-viewer-shell] .djs-shape[data-element-id='{node}']")).ToBeVisibleAsync();
		}
		Assert.Contains(model, fixture.RequestedModels.Skip(before), StringComparer.Ordinal);
	});

	private static async Task StageBindingAsync(IPage page, string feature, string value)
	{
		var select = Selection(page, feature);
		await ChooseAsync(select, value);
		await Assertions.Expect(select).ToHaveValueAsync(value);
		await Assertions.Expect(ApplyBinding(page, feature)).ToBeEnabledAsync();
		await Assertions.Expect(Consent(page)).ToHaveCountAsync(0);
	}

	private static async Task ApplyLocalChoiceAsync(IPage page, string value)
	{
		await StageBindingAsync(page, Generate, value);
		var select = Selection(page);
		await using var initial = await select.ElementHandleAsync();
		await ActivateAsync(ApplyBinding(page));
		// The panel refreshes the select after the saved binding has been read from the API.
		await initial.WaitForElementStateAsync(ElementState.Hidden);
		await Assertions.Expect(select).ToBeEnabledAsync();
		await Assertions.Expect(select).ToHaveValueAsync(value);
		await Assertions.Expect(ApplyBinding(page)).ToBeDisabledAsync();
	}

	private static async Task AssignCloudAsync(IPage page, Guid connection, string feature)
	{
		await StageBindingAsync(page, feature, connection.ToString("D"));
		await ActivateAsync(ApplyBinding(page, feature));
		await ActivateAsync(Consent(page).GetByTestId("ai-model-consent-confirm"));
		await Assertions.Expect(Consent(page)).ToHaveCountAsync(0);
		await Assertions.Expect(Binding(page, feature).GetByTestId("ai-model-revoke")).ToBeEnabledAsync();
		await Assertions.Expect(Selection(page, feature)).ToHaveValueAsync(connection.ToString("D"));
		await Assertions.Expect(ApplyBinding(page, feature)).ToBeDisabledAsync();
	}
}
