using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

/// <summary>Exercise the shipped element libraries through their Studio pages.</summary>
[Trait("Category", "LocalUiAcceptance")]
public sealed partial class ElementLibraryTests(StudioUiTestHost host) : IClassFixture<StudioUiTestHost>
{
	[Theory]
	[InlineData("bpmn", "Export XML", 10)]
	[InlineData("dmn", "Export DMN", 5)]
	[InlineData("cmmn", "Export CMMN", 7)]
	public async Task DiagramPalettePlacesAndExportsEachShapeAsync(string notation, string exportButton, int expectedShapes)
	{
		await using var context = await host.Browser.NewContextAsync(new() { ViewportSize = new() { Width = 1600, Height = 1000 } });
		var page = await context.NewPageAsync();
		var editor = page.GetByTestId($"{notation}-modeler-shell");
		var entries = editor.Locator(".djs-palette .entry[data-action^='create.']");
		// Old cmmn-js gives external label graphics a synthetic ID and no djs-label class.
		var shapes = editor.Locator(".djs-shape[data-element-id]:not(.djs-label):not([data-element-id$='_label'])");
		await page.GotoAsync($"{host.BaseAddress}{notation}-modeler");
		await entries.First.WaitForAsync();
		var actions = await entries.EvaluateAllAsync<string[]>("entries => entries.map(entry => entry.dataset.action)");
		Assert.Equal(expectedShapes, actions.Length);

		foreach (var action in actions)
		{
			// Start with an unoccupied drop target and the same template for every entry.
			await page.ReloadAsync();
			var entry = editor.Locator($".djs-palette [data-action='{action}']");
			await entry.ScrollIntoViewIfNeededAsync();
			Assert.True(await entry.EvaluateAsync<bool>("""
				async (entry, font) => {
				  const icon = getComputedStyle(entry, '::before');
				  if (icon.maskImage !== 'none') return parseFloat(icon.width) > 0 && parseFloat(icon.height) > 0;
				  const faces = await document.fonts.load('24px ' + font);
				  return faces.length > 0 && icon.fontFamily.includes(font) && !['none', 'normal', '""'].includes(icon.content);
				}
				""", notation), $"Missing {notation} palette icon for {action}");
			var existing = await ShapeIdsAsync(shapes);
			var drawing = editor.Locator(".djs-container > svg");
			await drawing.ScrollIntoViewIfNeededAsync();
			var target = drawing;
			float xFraction = .70f, yFraction = .63f;
			if (notation == "cmmn" && action != "create.casePlanModel")
			{
				var criterion = action == "create.criterion";
				target = editor.Locator(criterion
					? "[data-element-id='planItem_1'] > .djs-visual"
					: "[data-element-id='casePlanModel_1'] > .djs-visual");
				xFraction = criterion ? 0f : .65f;
				yFraction = criterion ? .50f : .70f;
			}

			await entry.ClickAsync();
			var bounds = await target.BoundingBoxAsync();
			Assert.NotNull(bounds);
			var x = bounds.X + (bounds.Width * xFraction);
			var y = bounds.Y + (bounds.Height * yFraction);
			await page.Mouse.MoveAsync(x, y, new() { Steps = 5 });
			await page.Mouse.ClickAsync(x, y);
			var added = (await ShapeIdsAsync(shapes)).Except(existing, StringComparer.Ordinal).ToArray();
			Assert.True(added.Length > 0, $"Palette entry {notation}/{action} did not place a shape");

			await page.GetByRole(AriaRole.Tab, new() { Name = "Viewer", Exact = true }).ClickAsync();
			var viewer = page.GetByTestId($"{notation}-viewer-shell");
			await viewer.Locator($"[data-element-id='{added[0]}']").First.WaitForAsync();
			Assert.Equal(0, await viewer.Locator(".djs-palette").CountAsync());
			var xml = XDocument.Parse(await DownloadAsync(page, exportButton));
			Assert.All(added, id => Assert.Contains(xml.Descendants(), el => (string?)el.Attribute("id") == id));
		}
	}

	[Fact]
	public async Task FormPaletteInsertsEveryFieldOnceAndPreviewsTheDraftAsync()
	{
		await using var context = await host.Browser.NewContextAsync(new() { ViewportSize = new() { Width = 1500, Height = 950 } });
		var page = await context.NewPageAsync();
		await page.GotoAsync($"{host.BaseAddress}form-builder");
		var editor = page.GetByTestId("form-builder-shell");
		var fields = editor.Locator(".fjs-palette-field[data-field-type]");
		await fields.First.WaitForAsync();
		var types = await fields.EvaluateAllAsync<string[]>("entries => entries.map(e => e.dataset.fieldType)");
		Assert.Equal(22, types.Length);
		using var initial = JsonDocument.Parse(await DownloadAsync(page, "Export JSON"));
		foreach (var type in types)
		{
			await editor.Locator($".fjs-palette-field[data-field-type='{type}']").ClickAsync();
		}
		await page.GetByRole(AriaRole.Tab, new() { Name = "Runtime Viewer" }).ClickAsync();
		var viewer = page.GetByTestId("form-viewer-shell");
		await viewer.Locator(".fjs-form-field-textarea textarea").First.WaitForAsync();
		Assert.Equal(0, await viewer.Locator(".fjs-palette-field").CountAsync());
		using var exported = JsonDocument.Parse(await DownloadAsync(page, "Export JSON"));
		var expected = initial.RootElement.GetProperty("components").EnumerateArray().Select(f => f.GetProperty("type").GetString()).Concat(types);
		var actual = exported.RootElement.GetProperty("components").EnumerateArray().Select(f => f.GetProperty("type").GetString());
		Assert.Equal(expected.Order(StringComparer.Ordinal), actual.Order(StringComparer.Ordinal));
	}

	private static Task<string[]> ShapeIdsAsync(ILocator shapes) =>
		shapes.EvaluateAllAsync<string[]>("nodes => nodes.map(node => node.dataset.elementId)");

	private static async Task<string> DownloadAsync(IPage page, string button)
	{
		var download = await page.RunAndWaitForDownloadAsync(() =>
			page.GetByRole(AriaRole.Button, new() { Name = button, Exact = true }).ClickAsync());
		await using var stream = await download.CreateReadStreamAsync();
		using var reader = new StreamReader(stream);
		return await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
	}
}
