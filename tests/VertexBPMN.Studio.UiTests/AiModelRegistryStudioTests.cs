using System.Globalization;
using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

[Trait("Category", "AiModelRegistryBrowser")]
public sealed partial class AiModelRegistryStudioTests(AiModelRegistryStudioFixture fixture) : IClassFixture<AiModelRegistryStudioFixture>
{
	private const string Generate = "modeling.generate";
	private static ILocator Registry(IPage page) => page.GetByTestId("ai-model-registry");
	private static ILocator Editor(IPage page) => page.GetByTestId("ai-model-editor");
	private static ILocator Row(IPage page, string name) =>
		page.GetByTestId("ai-model-row").Filter(new() { Has = page.GetByText(name, new() { Exact = true }) });
	private static ILocator Binding(IPage page, string feature = Generate) => page.GetByTestId($"ai-model-binding-{feature}");
	private static string Unique(string label) => $"{label} {Guid.NewGuid():N}";

	private async Task WithPageAsync(Func<IPage, Task> scenario)
	{
		Assert.SkipUnless(AiModelRegistryStudioFixture.Enabled, "Lokaler Lauf mit VERTEXBPMN_AI_MODELS_BROWSER=1.");
		var page = await fixture.CreatePageAsync();
		try
		{
			await page.GotoAsync(new Uri(fixture.Host.StudioBaseAddress, "configuration").AbsoluteUri);
			await scenario(page);
		}
		finally
		{
			await page.Context.CloseAsync();
		}
	}

	private static async Task ReachByTabAsync(ILocator control)
	{
		// Move in from the adjacent tab stop, so a mouse-only or tabindex=-1 control fails.
		await Assertions.Expect(control).ToBeEnabledAsync();
		await control.FocusAsync();
		await control.PressAsync("Shift+Tab");
		await control.Page.Keyboard.PressAsync("Tab");
		await Assertions.Expect(control).ToBeFocusedAsync();
	}

	private static async Task ActivateAsync(ILocator button)
	{
		await ReachByTabAsync(button);
		await button.PressAsync("Enter");
	}

	private static async Task CheckAsync(ILocator checkbox)
	{
		await ReachByTabAsync(checkbox);
		await checkbox.PressAsync("Space");
	}

	private static async Task ChooseAsync(ILocator select, string value)
	{
		await ReachByTabAsync(select);
		var index = await select.EvaluateAsync<int>(
			"(element, selected) => Array.from(element.options).filter(option => !option.disabled).findIndex(option => option.value === selected)", value);
		Assert.True(index >= 0, "Die erwartete Auswahloption fehlt.");
		await select.PressAsync("Alt+ArrowDown");
		await select.Page.Keyboard.PressAsync("Home");
		for (var i = 0; i < index; i++)
		{
			await select.Page.Keyboard.PressAsync("ArrowDown");
		}
		await select.Page.Keyboard.PressAsync("Enter");
	}

	private async Task<Guid> RegisterAsync(IPage page, string name, string model, string template = "ollama", string? key = null)
	{
		await ActivateAsync(Registry(page).GetByTestId("ai-model-add"));
		var editor = Editor(page);
		var templates = editor.GetByTestId("ai-model-template");
		if (!string.Equals(await templates.InputValueAsync(), template, StringComparison.Ordinal))
		{
			await ChooseAsync(templates, template);
			await Assertions.Expect(templates).ToHaveValueAsync(template);
		}
		if (key is not null)
		{
			await Assertions.Expect(editor.GetByTestId("ai-model-api-key")).ToBeVisibleAsync();
		}
		await editor.GetByTestId("ai-model-name").FillAsync(name);
		var endpoint = key is null ? fixture.OllamaEndpoint : AiModelRegistryStudioFixture.CloudEndpoint;
		await editor.GetByTestId("ai-model-base-url").FillAsync(endpoint.AbsoluteUri);
		await editor.GetByTestId("ai-model-model").FillAsync(model);
		if (key is not null)
		{
			await EnterMaskedKeyAsync(editor, key);
		}
		await ActivateAsync(editor.GetByTestId("ai-model-save"));
		var row = Row(page, name);
		await Assertions.Expect(row).ToBeVisibleAsync();
		await Assertions.Expect(editor).ToHaveCountAsync(0);
		return Guid.Parse((await row.GetAttributeAsync("data-id"))!, CultureInfo.InvariantCulture);
	}

	private static async Task EnterMaskedKeyAsync(ILocator editor, string key)
	{
		var field = editor.GetByTestId("ai-model-api-key");
		await Assertions.Expect(field).ToHaveAttributeAsync("type", "password");
		await field.FocusAsync();
		await field.Page.Keyboard.InsertTextAsync("   Bearer  " + key + "  ");
		await field.PressAsync("Tab");
	}

	private static async Task AssertKeyAbsentAsync(IPage page, string key)
	{
		var leaked = await page.EvaluateAsync<bool>("""
			value => document.documentElement.outerHTML.includes(value) ||
			    Array.from(document.querySelectorAll('input,textarea')).some(field => field.value.includes(value))
			""", key);
		Assert.False(leaked, "Der eingegebene Schlüssel ist im DOM lesbar.");
	}

	private static async Task AssertKeyFieldEmptyAsync(ILocator editor)
	{
		var field = editor.GetByTestId("ai-model-api-key");
		var empty = await field.EvaluateAsync<bool>("element => element.value.length === 0");
		Assert.True(empty, "Das erneut geöffnete Schlüsselfeld enthält einen Wert.");
	}
}
