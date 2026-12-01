using System.Text;
using System.Xml.Linq;
using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

[Trait("Category", "LocalUiAcceptance")]
public sealed class BpmnCreateMenuTests(StudioUiTestHost host) : IClassFixture<StudioUiTestHost>
{
	private const string PlacementDiagram = """
		<bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:bpmndi="http://www.omg.org/spec/BPMN/20100524/DI" xmlns:dc="http://www.omg.org/spec/DD/20100524/DC" targetNamespace="urn:placement-test">
		  <bpmn:process id="Process">
		    <bpmn:transaction id="Transaction" />
		    <bpmn:subProcess id="EventSubProcess" triggeredByEvent="true" />
		  </bpmn:process>
		  <bpmndi:BPMNDiagram id="Diagram"><bpmndi:BPMNPlane id="Plane" bpmnElement="Process">
		    <bpmndi:BPMNShape id="Transaction_di" bpmnElement="Transaction" isExpanded="true"><dc:Bounds x="100" y="350" width="270" height="180" /></bpmndi:BPMNShape>
		    <bpmndi:BPMNShape id="EventSubProcess_di" bpmnElement="EventSubProcess" isExpanded="true"><dc:Bounds x="430" y="350" width="270" height="180" /></bpmndi:BPMNShape>
		  </bpmndi:BPMNPlane></bpmndi:BPMNDiagram>
		</bpmn:definitions>
		""";

	[Fact]
	public async Task AllCreateMenuEntriesPlaceAndSerializeOnValidTargetsAsync()
	{
		await using var context = await host.Browser.NewContextAsync(new() { ViewportSize = new() { Width = 1600, Height = 1000 } });
		var page = await context.NewPageAsync();
		await page.GotoAsync(new Uri(host.BaseAddress, "bpmn-modeler").ToString());
		var editor = page.GetByTestId("bpmn-modeler-shell");
		var openMenu = editor.Locator(".djs-palette [data-action=create]");
		await editor.Locator("[data-modeler-ready=true]").WaitForAsync();
		var fixture = new FilePayload { Name = "placements.bpmn", MimeType = "application/xml", Buffer = Encoding.UTF8.GetBytes(PlacementDiagram) };
		var input = page.GetByTestId("bpmn-import-file");
		await input.SetInputFilesAsync(fixture);
		await editor.Locator("[data-element-id=Transaction]").First.WaitForAsync();
		await openMenu.ClickAsync();
		var entries = page.GetByRole(AriaRole.Listbox).GetByRole(AriaRole.Option);
		await entries.First.WaitForAsync();
		var ids = await entries.EvaluateAllAsync<string[]>("options => options.map(option => option.dataset.id)");
		Assert.Equal(67, ids.Length);
		foreach (var id in ids)
		{
			await page.Locator($".djs-popup [role=option][data-id='{id}']").ClickAsync();
			await PlaceOnValidTargetAsync(page, editor, id);
			var selected = editor.Locator(".djs-shape.selected");
			await Assertions.Expect(selected, $"Placed {id}").ToHaveCountAsync(1);
			var shapeId = await selected.GetAttributeAsync("data-element-id");
			Assert.False(string.IsNullOrEmpty(shapeId));
			await page.GetByRole(AriaRole.Tab, new() { Name = "XML", Exact = true }).ClickAsync();
			await page.WaitForFunctionAsync("id => document.querySelector('[data-testid=bpmn-xml-preview] textarea')?.value.includes(id)", shapeId);
			var xml = await page.GetByTestId("bpmn-xml-preview").GetByRole(AriaRole.Textbox).InputValueAsync();
			var shape = Assert.Single(XDocument.Parse(xml).Descendants(), element => (string?)element.Attribute("id") == shapeId);
			if (id.Contains("boundary", StringComparison.Ordinal))
			{
				Assert.Equal("Transaction", (string?)shape.Attribute("attachedToRef"));
			}
			await input.SetInputFilesAsync(fixture);
			await Assertions.Expect(editor.Locator($"[data-element-id='{shapeId}']")).ToHaveCountAsync(0);
			await openMenu.ClickAsync();
		}
	}

	[Fact]
	public async Task SearchPlaceValidatePreviewAndReopenAttachedBoundaryTimerAsync()
	{
		await using var context = await host.Browser.NewContextAsync(new() { ViewportSize = new() { Width = 1280, Height = 800 } });
		var page = await context.NewPageAsync();
		await page.GotoAsync(new Uri(host.BaseAddress, "bpmn-modeler").ToString());
		var editor = page.GetByTestId("bpmn-modeler-shell");
		await SelectFromMenuAsync(page, editor, "Service task");
		await editor.Locator(".djs-container > svg").ClickAsync(new() { Position = new() { X = 290, Y = 330 } });
		var task = editor.Locator(".djs-shape.selected");
		var taskId = await task.GetAttributeAsync("data-element-id");
		Assert.False(string.IsNullOrEmpty(taskId));
		await SelectFromMenuAsync(page, editor, "Timer boundary event");
		var taskBounds = await editor.Locator($".djs-element[data-element-id='{taskId}'] .djs-visual").BoundingBoxAsync();
		Assert.NotNull(taskBounds);
		await page.Mouse.ClickAsync(taskBounds.X + (taskBounds.Width / 2), taskBounds.Y + taskBounds.Height - 1);

		await page.GetByRole(AriaRole.Button, new() { Name = "Validate", Exact = true }).ClickAsync();
		await page.GetByRole(AriaRole.Tab, new() { Name = "XML", Exact = true }).ClickAsync();
		var preview = page.GetByTestId("bpmn-xml-preview").GetByRole(AriaRole.Textbox);
		await page.WaitForFunctionAsync("() => document.querySelector('[data-testid=bpmn-xml-preview] textarea')?.value.includes('timerEventDefinition')");
		var xml = await preview.InputValueAsync();
		var document = XDocument.Parse(xml);
		XNamespace bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
		Assert.Equal(taskId, (string?)document.Descendants(bpmn + "serviceTask").Single().Attribute("id"));
		var timer = Assert.Single(document.Descendants(bpmn + "boundaryEvent"));
		Assert.Equal(taskId, (string?)timer.Attribute("attachedToRef"));
		Assert.NotNull(timer.Element(bpmn + "timerEventDefinition"));
		var timerId = (string)timer.Attribute("id")!;
		await page.GetByRole(AriaRole.Tab, new() { Name = "Viewer", Exact = true }).ClickAsync();
		var viewer = page.GetByTestId("bpmn-viewer-shell");
		await Assertions.Expect(viewer.Locator($".djs-element[data-element-id='{timerId}']")).ToBeVisibleAsync();
		await Assertions.Expect(viewer.Locator(".djs-palette")).ToHaveCountAsync(0);

		await page.ReloadAsync();
		await editor.Locator("[data-modeler-ready=true]").WaitForAsync();
		await page.GetByTestId("bpmn-import-file").SetInputFilesAsync(new FilePayload
		{
			Name = "library.bpmn",
			MimeType = "application/xml",
			Buffer = Encoding.UTF8.GetBytes(xml)
		});
		await Assertions.Expect(editor.Locator($".djs-element[data-element-id='{timerId}']")).ToBeVisibleAsync();
	}

	[Theory]
	[InlineData(StudioUiTestHost.DeployedBpmn)]
	[InlineData("<bpmn:broken>")]
	public async Task ViewerCanRecoverFromSourceWithoutARenderableDiagramAsync(string invalidDiagram)
	{
		await using var context = await host.Browser.NewContextAsync();
		var page = await context.NewPageAsync();
		await page.GotoAsync(new Uri(host.BaseAddress, "bpmn-modeler").ToString());
		await page.GetByTestId("bpmn-modeler-shell").Locator("[data-modeler-ready=true]").WaitForAsync();
		var status = await page.EvaluateAsync<string>("""
			async invalidXml => {
			    const { BpmnViewerInterop } = await import('/js/bpmn-viewer.js');
			    const host = document.createElement('div');
			    host.id = 'viewer-recovery';
			    document.body.append(host);
			    const viewer = await BpmnViewerInterop.createViewer(host.id, invalidXml);
			    const message = host.querySelector('[role=alert]')?.textContent;
			    const response = await fetch('/data/DefaultBpmn.xml');
			    await BpmnViewerInterop.loadXml(viewer, await response.text());
			    return message;
			}
			""", invalidDiagram);
		Assert.Contains("Cannot display this BPMN source", status, StringComparison.Ordinal);
		var viewer = page.Locator("#viewer-recovery");
		await Assertions.Expect(viewer.GetByRole(AriaRole.Alert)).ToHaveCountAsync(0);
		await Assertions.Expect(viewer.Locator(".djs-element[data-element-id='StartEvent_1']")).ToBeAttachedAsync();
	}

	private static async Task SelectFromMenuAsync(IPage page, ILocator editor, string name)
	{
		await editor.Locator(".djs-palette [data-action=create]").ClickAsync();
		await Assertions.Expect(page.Locator(".djs-popup")).ToBeInViewportAsync(new() { Ratio = .99f });
		await page.Locator(".djs-popup").GetByRole(AriaRole.Combobox).FillAsync(name);
		await page.GetByRole(AriaRole.Listbox).GetByText(name, new() { Exact = true }).ClickAsync();
	}

	private static async Task PlaceOnValidTargetAsync(IPage page, ILocator editor, string id)
	{
		var target = editor.Locator(".djs-container > svg");
		float xFraction = .73f, yFraction = .20f;
		if (id.Contains("boundary", StringComparison.Ordinal) || id == "create-cancel-end")
		{
			target = editor.Locator("[data-element-id=Transaction] > .djs-visual");
			xFraction = .45f;
			yFraction = id == "create-cancel-end" ? .65f : .99f;
		}
		else if (id.StartsWith("create-replace-with-non-interrupting-", StringComparison.Ordinal))
		{
			target = editor.Locator("[data-element-id=EventSubProcess] > .djs-visual");
			xFraction = .45f;
			yFraction = .65f;
		}

		await target.ScrollIntoViewIfNeededAsync();
		var box = await target.BoundingBoxAsync();
		Assert.NotNull(box);
		var x = box.X + (box.Width * xFraction);
		var y = box.Y + (box.Height * yFraction);
		await page.Mouse.MoveAsync(x, y, new() { Steps = 5 });
		await page.Mouse.ClickAsync(x, y);
	}
}
