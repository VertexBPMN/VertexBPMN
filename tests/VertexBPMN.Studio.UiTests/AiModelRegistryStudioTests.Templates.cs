using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

public sealed partial class AiModelRegistryStudioTests
{
	private static readonly string[] TemplateValues = ["ollama", "lm-studio", "llama-cpp", "openai", "anthropic", "compatible"];
	private static readonly string[] TemplateTitles = ["Ollama", "LM Studio", "llama.cpp-Server", "OpenAI", "Anthropic", "OpenAI-kompatibler Cloud-Dienst"];

	[Fact]
	public Task AllProviderTemplatesAreSelectableInTheGermanEditor() => WithPageAsync(async page =>
	{
		await ActivateAsync(Registry(page).GetByRole(AriaRole.Button, new() { Name = "Verbindung hinzufügen" }));
		var editor = Editor(page);
		var template = editor.GetByLabel("Vorlage");
		var options = template.Locator("option");
		await Assertions.Expect(options).ToHaveTextAsync(TemplateTitles);
		foreach (var value in TemplateValues)
		{
			await ChooseAsync(template, value);
			var displayName = TemplateTitles[Array.IndexOf(TemplateValues, value)];
			await Assertions.Expect(editor.GetByLabel("Name", new() { Exact = true })).ToHaveValueAsync(displayName);
			var key = editor.GetByLabel("API-Schlüssel", new() { Exact = true });
			if (value is "openai" or "anthropic" or "compatible")
			{
				await Assertions.Expect(key).ToHaveAttributeAsync("type", "password");
			}
			else
			{
				await Assertions.Expect(key).ToHaveCountAsync(0);
			}
		}
		await Assertions.Expect(editor.GetByLabel("Zeitlimit in Sekunden (optional)")).ToBeVisibleAsync();
		await Assertions.Expect(editor.GetByLabel("Modellkennung")).ToBeVisibleAsync();
		await Assertions.Expect(editor.GetByLabel("Basisadresse")).ToBeVisibleAsync();
		await Assertions.Expect(editor.GetByRole(AriaRole.Button, new() { Name = "Speichern" })).ToBeVisibleAsync();
		await ActivateAsync(editor.GetByRole(AriaRole.Button, new() { Name = "Abbrechen" }));
		await Assertions.Expect(editor).ToHaveCountAsync(0);
	});

	[Fact]
	public Task OpenAiTemplateDisplaysReasoningOnlyForTheConfiguredModelFamily() => WithPageAsync(async page =>
	{
		await ActivateAsync(Registry(page).GetByTestId("ai-model-add"));
		var editor = Editor(page);
		await ChooseAsync(editor.GetByTestId("ai-model-template"), "openai");
		var model = editor.GetByLabel("Modellkennung");
		await Assertions.Expect(model).ToHaveValueAsync("gpt-6.2-astra");
		var reasoning = editor.GetByLabel("Denkaufwand (optional)");
		await Assertions.Expect(reasoning).ToHaveValueAsync("medium");
		await model.FillAsync("anderes-modell");
		await Assertions.Expect(reasoning).ToHaveCountAsync(0);
		await model.FillAsync("gpt-6.2");
		await Assertions.Expect(reasoning).ToHaveValueAsync("medium");
		await editor.GetByLabel("Name", new() { Exact = true }).FillAsync(Unique("Verworfen"));
		await ActivateAsync(editor.GetByTestId("ai-model-cancel"));
		await Assertions.Expect(editor).ToHaveCountAsync(0);
	});
}
