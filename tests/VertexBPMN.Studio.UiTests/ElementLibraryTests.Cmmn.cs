using System.Text;
using System.Xml.Linq;
using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

public sealed partial class ElementLibraryTests
{
	[Fact]
	public async Task CmmnNestedCaseWithoutDiagramRoundTripsAndRetainsAuthoredLayoutAsync()
	{
		const string semanticCase = """
			<definitions xmlns="http://www.omg.org/spec/CMMN/20151109/MODEL" id="Definitions" targetNamespace="urn:studio:test">
			  <case id="Case">
			    <casePlanModel id="Plan">
			      <planItem id="StageItem" definitionRef="Stage" />
			      <stage id="Stage">
			        <planItem id="ReviewItem" definitionRef="Review" />
			        <humanTask id="Review" name="Nested review" />
			      </stage>
			    </casePlanModel>
			  </case>
			</definitions>
			""";
		await using var context = await host.Browser.NewContextAsync();
		var page = await context.NewPageAsync();
		await page.GotoAsync($"{host.BaseAddress}cmmn-modeler");
		var editor = page.GetByTestId("cmmn-modeler-shell");
		await editor.Locator("[data-modeler-ready='true']").WaitForAsync();

		await ImportCaseAsync(page, "semantic.cmmn", semanticCase);
		var nestedShape = editor.Locator(".djs-shape[data-element-id='ReviewItem']");
		await Assertions.Expect(nestedShape).ToBeVisibleAsync();
		var document = XDocument.Parse(await DownloadAsync(page, "Export CMMN"));
		XNamespace model = "http://www.omg.org/spec/CMMN/20151109/MODEL";
		var stage = Assert.Single(document.Descendants(model + "stage"));
		Assert.Equal("Review", (string?)stage.Element(model + "planItem")?.Attribute("definitionRef"));
		Assert.Equal("Nested review", (string?)stage.Element(model + "humanTask")?.Attribute("name"));

		var bounds = ReviewItemBounds(document);
		var authoredX = (int)bounds.Attribute("x")! + 12;
		bounds.SetAttributeValue("x", authoredX);
		await ImportCaseAsync(page, "authored.cmmn", document.ToString());
		await page.GetByRole(AriaRole.Tab, new() { Name = "Viewer", Exact = true }).ClickAsync();
		var viewer = page.GetByTestId("cmmn-viewer-shell");
		await Assertions.Expect(viewer.Locator(".djs-shape[data-element-id='ReviewItem']")).ToBeVisibleAsync();
		var exported = XDocument.Parse(await DownloadAsync(page, "Export CMMN"));
		Assert.Equal(authoredX, (int)ReviewItemBounds(exported).Attribute("x")!);
	}

	private static XElement ReviewItemBounds(XDocument document)
	{
		XNamespace diagram = "http://www.omg.org/spec/CMMN/20151109/CMMNDI";
		XNamespace coordinates = "http://www.omg.org/spec/CMMN/20151109/DC";
		var shape = Assert.Single(document.Descendants(diagram + "CMMNShape"), element =>
			(string?)element.Attribute("cmmnElementRef") == "ReviewItem");
		return Assert.Single(shape.Elements(coordinates + "Bounds"));
	}

	private static async Task ImportCaseAsync(IPage page, string fileName, string xml)
	{
		await page.GetByTestId("cmmn-import-file").SetInputFilesAsync(new FilePayload
		{
			Name = fileName,
			MimeType = "application/xml",
			Buffer = Encoding.UTF8.GetBytes(xml)
		});
		await page.GetByText($"Imported {fileName}.", new() { Exact = true }).WaitForAsync();
	}
}
