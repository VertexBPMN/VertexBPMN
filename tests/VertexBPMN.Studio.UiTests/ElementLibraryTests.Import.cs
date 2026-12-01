using System.Text;
using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

public sealed partial class ElementLibraryTests
{
	[Theory]
	[InlineData("dmn", "Export DMN")]
	[InlineData("cmmn", "Export CMMN")]
	public async Task InvalidDiagramRemainsExportableAndBothSurfacesRecoverAsync(string notation, string exportButton)
	{
		const string invalid = "<broken>";
		await using var context = await host.Browser.NewContextAsync();
		var page = await context.NewPageAsync();
		await page.GotoAsync($"{host.BaseAddress}{notation}-modeler");
		var editor = page.GetByTestId($"{notation}-modeler-shell");
		await editor.Locator("[data-modeler-ready='true']").WaitForAsync();
		var valid = await DownloadAsync(page, exportButton);
		var upload = page.GetByTestId($"{notation}-import-file");
		await upload.SetInputFilesAsync(DiagramFile("invalid", notation, invalid));
		await Assertions.Expect(editor.GetByRole(AriaRole.Alert)).ToBeVisibleAsync();
		await Assertions.Expect(editor.Locator(".djs-palette")).ToHaveCountAsync(0);
		Assert.Equal(invalid, await DownloadAsync(page, exportButton));

		await page.GetByRole(AriaRole.Tab, new() { Name = "Viewer", Exact = true }).ClickAsync();
		var viewer = page.GetByTestId($"{notation}-viewer-shell");
		await Assertions.Expect(viewer.GetByRole(AriaRole.Alert)).ToBeVisibleAsync();
		await upload.SetInputFilesAsync(DiagramFile("recovered", notation, valid));
		await Assertions.Expect(editor.Locator(".djs-palette [data-action^='create.']").First).ToBeVisibleAsync();
		await Assertions.Expect(viewer.Locator(".djs-shape[data-element-id]").First).ToBeVisibleAsync();
		await Assertions.Expect(editor.GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);
		await Assertions.Expect(viewer.GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);
	}

	private static FilePayload DiagramFile(string name, string notation, string xml) => new()
	{
		Name = $"{name}.{notation}",
		MimeType = "application/xml",
		Buffer = Encoding.UTF8.GetBytes(xml)
	};
}
