using System.Text;
using System.Text.Json;
using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

public sealed partial class ElementLibraryTests
{
	[Theory]
	[InlineData("null")]
	[InlineData("""{"type":"default","components":[{"type":"unknown-field"}]}""")]
	public async Task RejectedFormImportPreservesDraftAndPreviewAsync(string invalidSchema)
	{
		await using var context = await host.Browser.NewContextAsync();
		var page = await context.NewPageAsync();
		await page.GotoAsync($"{host.BaseAddress}form-builder");
		var editor = page.GetByTestId("form-builder-shell");
		var note = editor.Locator(".fjs-palette-field[data-field-type='textarea']");
		await note.ClickAsync();
		var import = page.GetByTestId("form-import-file");
		await import.SetInputFilesAsync(new FilePayload { Name = "invalid.json", MimeType = "application/json", Buffer = Encoding.UTF8.GetBytes(invalidSchema) });
		await page.GetByText("Form import failed:").First.WaitForAsync();
		Assert.Equal(0, await page.GetByText("Imported invalid.json.", new() { Exact = true }).CountAsync());
		await note.ClickAsync();
		await page.GetByRole(AriaRole.Tab, new() { Name = "Runtime Viewer" }).ClickAsync();
		var viewer = page.GetByTestId("form-viewer-shell");
		await Assertions.Expect(viewer.Locator(".fjs-form-field-textarea")).ToHaveCountAsync(2);
		using var exported = JsonDocument.Parse(await DownloadAsync(page, "Export JSON"));
		Assert.Equal(2, exported.RootElement.GetProperty("components").EnumerateArray().Count(field => field.GetProperty("type").GetString() == "textarea"));

		await import.SetInputFilesAsync(new FilePayload { Name = "replacement.json", MimeType = "application/json", Buffer = """{"type":"default","components":[{"type":"checkbox","label":"Approved"}]}"""u8.ToArray() });
		await page.GetByText("Imported replacement.json.", new() { Exact = true }).WaitForAsync();
		await Assertions.Expect(viewer.GetByLabel("Approved", new() { Exact = true })).ToBeVisibleAsync();
	}

	[Fact]
	public async Task NarrowFormEditorSupportsDragAndKeyboardInsertionAsync()
	{
		await using var context = await host.Browser.NewContextAsync(new() { ViewportSize = new() { Width = 390, Height = 844 } });
		var page = await context.NewPageAsync();
		await page.GotoAsync($"{host.BaseAddress}form-builder");
		var editor = page.GetByTestId("form-builder-shell");
		var source = editor.Locator(".fjs-palette-field[data-field-type='textarea']");
		var target = editor.Locator(".fjs-editor-form-root");
		await source.WaitForAsync();
		Assert.True(await editor.EvaluateAsync<bool>("""
			host => {
			    const bounds = selector => host.querySelector(selector).getBoundingClientRect();
			    const canvas = bounds('.bpmn-io-canvas');
			    const panels = ['.fjs-palette-container', '.fjs-form-container', '.fjs-properties-container'].map(bounds);
			    return panels.every(rect => rect.left >= canvas.left - 1 && rect.right <= canvas.right + 1 && rect.height > 0) &&
			        panels[0].bottom <= panels[1].top + 1 && panels[1].bottom <= panels[2].top + 1;
			}
			"""));

		await editor.ScrollIntoViewIfNeededAsync();
		await source.ScrollIntoViewIfNeededAsync();
		var handle = await source.BoundingBoxAsync();
		var dropZone = await target.BoundingBoxAsync();
		Assert.NotNull(handle);
		Assert.NotNull(dropZone);
		await page.Mouse.MoveAsync(handle.X + (handle.Width / 2), handle.Y + (handle.Height / 2));
		await page.Mouse.DownAsync();
		await page.Mouse.MoveAsync(dropZone.X + (dropZone.Width / 2), dropZone.Y + (dropZone.Height * 0.8f), new() { Steps = 20 });
		await page.Mouse.UpAsync();
		var fields = editor.Locator(".fjs-form-container .fjs-form-field-textarea");
		await fields.First.WaitForAsync();
		await source.PressAsync("Enter");
		await source.PressAsync("Space");
		using var exported = JsonDocument.Parse(await DownloadAsync(page, "Export JSON"));
		Assert.Equal(3, exported.RootElement.GetProperty("components").EnumerateArray().Count(field => field.GetProperty("type").GetString() == "textarea"));
	}
}
