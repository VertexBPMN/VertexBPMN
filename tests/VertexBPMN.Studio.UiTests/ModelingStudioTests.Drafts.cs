using System.Diagnostics;
using Microsoft.Playwright;

using Xunit;

namespace VertexBPMN.Studio.UiTests;

public sealed partial class ModelingStudioTests
{
	private static readonly string[] InvoiceNodes = ["s", "check", "threshold", "approve", "paid"];

	[Fact]
	public Task ConfiguredDescriptionLimitShowsActionableMessage() => WithPageAsync(async page =>
	{
		await page.GotoAsync(new Uri(Host.StudioBaseAddress, "ai-modeler").AbsoluteUri);
		await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "AI Modeler", Exact = true })).ToBeVisibleAsync();
		await Assertions.Expect(page).ToHaveTitleAsync("Text to BPMN");
		await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Text to BPMN", Exact = true })).ToBeVisibleAsync();
		await page.GetByLabel("Prozessbeschreibung").FillAsync(new string('a', 201));
		await Button(page, "Generate").ClickAsync();
		await Assertions.Expect(page.GetByText("Bitte die Prozessbeschreibung oder die angegebene Revision prüfen.", new() { Exact = true })).ToBeVisibleAsync();
	});

	[Fact]
	public Task SecondTabCannotSubmitStaleRevision() => WithPageAsync(async page =>
	{
		await GenerateAsync(page, "Rechnungsfreigabe");
		var second = await page.Context.NewPageAsync();
		try
		{
			var draftPath = new Uri(page.Url).AbsolutePath;
			Assert.StartsWith("/ai-modeler/", draftPath, StringComparison.Ordinal);
			var id = Guid.Parse(draftPath.Split('/')[^1]);
			await second.GotoAsync(new Uri(Host.StudioBaseAddress, $"ki-entwurf/{id:D}").AbsoluteUri);
			await second.GetByLabel("Prozessbeschreibung").FillAsync("Bearbeitung");
			await Button(page, "Zur Freigabe einreichen").ClickAsync();
			await Assertions.Expect(Button(page, "Freigeben")).ToBeEnabledAsync();
			await Button(second, "Zur Freigabe einreichen").ClickAsync();
			await Assertions.Expect(second.GetByText("Die Revision oder der Zustand hat sich geändert. Bitte den Entwurf erneut laden.", new() { Exact = true })).ToBeVisibleAsync();
		}
		finally
		{
			await second.CloseAsync();
		}
	});

	[Fact]
	public Task InvoiceShowsFiveShapesAndOpensInModeler() => WithPageAsync(async page =>
	{
		await GenerateAsync(page, "Rechnungsfreigabe");
		var shapes = page.Locator("[data-testid=bpmn-viewer-shell] .djs-shape[data-element-id]");
		foreach (var id in InvoiceNodes)
		{
			await Assertions.Expect(shapes.And(page.Locator($"[data-element-id='{id}']"))).ToBeVisibleAsync();
		}
		await page.GetByRole(AriaRole.Link, new() { Name = "Im Modeler öffnen" }).ClickAsync();
		await Assertions.Expect(page.Locator("[data-testid=bpmn-modeler-shell] [data-element-id='threshold']").First).ToBeVisibleAsync();
		await Assertions.Expect(Button(page, "Deploy BPMN")).ToBeDisabledAsync();
	});

	[Fact]
	public Task InvalidAndUnboundModelsShowActionableDiagnostics() => WithPageAsync(async page =>
	{
		await GenerateAsync(page, "Ungültig");
		await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Diagnosen" })).ToBeVisibleAsync();
		await Assertions.Expect(Button(page, "Zur Freigabe einreichen")).ToBeDisabledAsync();
		await GenerateAsync(page, "Serviceaufgabe");
		await Button(page, "Element check markieren").ClickAsync();
		await Assertions.Expect(page.Locator(".vertex-diagnostic[data-element-id='check']")).ToBeVisibleAsync();
		await Assertions.Expect(Button(page, "Zur Freigabe einreichen")).ToBeDisabledAsync();
	});

	[Fact]
	public Task OnlyApprovedRevisionCanBeDeployed() => WithPageAsync(async page =>
	{
		await GenerateAsync(page, "Rechnungsfreigabe");
		await Assertions.Expect(Button(page, "Bereitstellen")).ToBeDisabledAsync();
		await Button(page, "Zur Freigabe einreichen").ClickAsync();
		await Assertions.Expect(Button(page, "Freigeben")).ToBeEnabledAsync();
		await Assertions.Expect(Button(page, "Bereitstellen")).ToBeDisabledAsync();
		await Button(page, "Freigeben").ClickAsync();
		await Button(page, "Bereitstellen").ClickAsync();
		await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Bereitgestellt" })).ToBeVisibleAsync();
	});

	[Fact]
	public Task ModelFailureShowsGermanMessageWithinDeadline() => WithPageAsync(async page =>
	{
		await page.GotoAsync(new Uri(Host.StudioBaseAddress, "ai-modeler").AbsoluteUri);
		await page.GetByLabel("Prozessbeschreibung").FillAsync("Modellfehler");
		var watch = Stopwatch.StartNew();
		await Button(page, "Generate").ClickAsync();
		await page.GetByText("Das lokale Sprachmodell ist nicht verfügbar.", new() { Exact = true })
			.WaitForAsync(new() { Timeout = 3000 });
		Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3));
	});
}
