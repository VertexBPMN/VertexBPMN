using System.Runtime.CompilerServices;
using Microsoft.Playwright;

using Xunit;

namespace VertexBPMN.Studio.UiTests;

[Trait("Category", "AiModelingBrowser")]
public sealed partial class ModelingStudioTests(ModelingStudioFixture fixture) : IClassFixture<ModelingStudioFixture>
{
	private LocalStudioE2ETestHost Host => fixture.Host;

	private async Task WithPageAsync(Func<IPage, Task> scenario, [CallerMemberName] string name = "")
	{
		Assert.SkipUnless(ModelingStudioFixture.Enabled, "Lokaler Lauf mit VERTEXBPMN_MODELING_BROWSER=1.");
		var page = await Host.CreatePageAsync(name);
		try
		{
			await scenario(page);
		}
		finally
		{
			await Host.ClosePageAsync(page);
		}
	}

	private async Task GenerateAsync(IPage page, string description)
	{
		await page.GotoAsync(new Uri(Host.StudioBaseAddress, "ki-entwurf").AbsoluteUri);
		await page.GetByLabel("Prozessbeschreibung").FillAsync(description);
		await page.GetByRole(AriaRole.Button, new() { Name = "Entwurf erzeugen" }).ClickAsync();
		await page.GetByRole(AriaRole.Heading, new() { Name = "Entwurf", Exact = true }).WaitForAsync();
	}

	private static ILocator Button(IPage page, string label) =>
		page.GetByRole(AriaRole.Button, new() { Name = label, Exact = true });
}
