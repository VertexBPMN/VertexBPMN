using Microsoft.Playwright;

using Xunit;

namespace VertexBPMN.Studio.UiTests;

public sealed partial class ModelingStudioTests
{
	[Fact]
	public Task UnknownDraftShowsGermanError() => WithPageAsync(async page =>
	{
		await page.GotoAsync(new Uri(Host.StudioBaseAddress, $"ai-modeler/{Guid.NewGuid():D}").AbsoluteUri);
		await Assertions.Expect(page.GetByRole(AriaRole.Alert).Filter(new() { HasText = "Der Entwurf wurde nicht gefunden." })).ToBeVisibleAsync();
	});

	[Fact]
	public async Task ReadOnlyUserCanViewButCannotApprove()
	{
		string? draftUrl = null;
		await WithPageAsync(async page =>
		{
			await GenerateAsync(page, "Rechnungsfreigabe");
			await Button(page, "Zur Freigabe einreichen").ClickAsync();
			await Assertions.Expect(Button(page, "Freigeben")).ToBeEnabledAsync();
			draftUrl = page.Url;
		});
		try
		{
			await Host.StartModelingStudioAsync("ReadOnly");
			await WithPageAsync(async page =>
			{
				await page.GotoAsync(draftUrl!);
				await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Zur Freigabe eingereicht" })).ToBeVisibleAsync();
				await Assertions.Expect(Button(page, "Freigeben")).ToHaveCountAsync(0);
				await Assertions.Expect(Button(page, "Bereitstellen")).ToHaveCountAsync(0);
			});
		}
		finally { await Host.StartModelingStudioAsync("Admin"); }
	}

	[Fact]
	public Task FlagOffHidesPageAndNavigation() => WithPageAsync(async page =>
	{
		await Host.SetModelingFlagAsync(false);
		try
		{
			var response = await page.APIRequest.GetAsync(new Uri(Host.StudioBaseAddress, "ai-modeler").AbsoluteUri);
			Assert.Equal(404, response.Status);
			await page.GotoAsync(Host.StudioBaseAddress.AbsoluteUri);
			await Assertions.Expect(page.GetByLabel("Prozessbeschreibung")).ToHaveCountAsync(0);
			await Assertions.Expect(page.GetByRole(AriaRole.Link, new() { Name = "AI Modeler" })).ToHaveCountAsync(0);
		}
		finally { await Host.SetModelingFlagAsync(true); }
	});
}
