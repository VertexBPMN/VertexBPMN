using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

public sealed class PublishedPortalPwaTests
{
	[Fact]
	[Trait("Category", "PublishedPortalPwa")]
	public async Task PublishedPortalBootsOnlineAndReloadsItsShellOffline()
	{
		var url = Environment.GetEnvironmentVariable("VERTEXBPMN_TEST_PUBLISHED_PORTAL");
		Assert.SkipWhen(string.IsNullOrWhiteSpace(url), "Set VERTEXBPMN_TEST_PUBLISHED_PORTAL to the local published portal URL.");
		var portal = new Uri(url);
		Assert.True(portal.IsLoopback, "The portal publish test needs a loopback URL.");
		using var playwright = await Playwright.CreateAsync();
		await using var browser = await playwright.Chromium.LaunchAsync(new() { ExecutablePath = global::Chromium.Path });
		await using var context = await browser.NewContextAsync();
		var page = await context.NewPageAsync();
		await page.GotoAsync(new Uri(portal, "inbox").AbsoluteUri);
		await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Task Inbox" })).ToBeVisibleAsync();
		await Assertions.Expect(page.GetByText("Failed to load inbox: http_401")).ToBeVisibleAsync();
		var iconSizes = await page.EvaluateAsync<int[]>("""
			async () => {
			    const manifest = await (await fetch('manifest.webmanifest')).json();
			    return Promise.all(manifest.icons.map(async icon => {
			        const image = await createImageBitmap(await (await fetch(icon.src)).blob());
			        return image.width === image.height ? image.width : 0;
			    }));
			}
			""");
		Assert.Contains(192, iconSizes);
		Assert.Contains(512, iconSizes);
		await page.WaitForFunctionAsync("() => navigator.serviceWorker.controller !== null");

		await context.SetOfflineAsync(true);
		var offline = await page.GotoAsync(new Uri(portal, "?offline-reload").AbsoluteUri);
		Assert.NotNull(offline);
		Assert.True(offline.FromServiceWorker);
		await Assertions.Expect(page).ToHaveTitleAsync("Home");
	}
}
