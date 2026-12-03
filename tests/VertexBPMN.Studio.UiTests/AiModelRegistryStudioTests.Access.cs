using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

public sealed partial class AiModelRegistryStudioTests
{
	[Fact]
	public Task DisabledFlagPreservesTheExistingConfigurationPage() => WithPageAsync(async page =>
	{
		await Assertions.Expect(Registry(page).GetByTestId("ai-model-add")).ToBeEnabledAsync();
		await fixture.SetRegistryFlagAsync(false);
		try
		{
			await page.ReloadAsync();
			await AssertExistingConfigurationAsync(page);
			await Assertions.Expect(Registry(page)).ToHaveCountAsync(0);
		}
		finally
		{
			await fixture.SetRegistryFlagAsync(true);
		}
		await page.ReloadAsync();
		await Assertions.Expect(Registry(page).GetByTestId("ai-model-add")).ToBeEnabledAsync();
	});

	[Fact]
	public async Task ReadOnlyUserSeesTheExistingConfigurationWithoutTheRegistry()
	{
		await WithPageAsync(page => Assertions.Expect(Registry(page).GetByTestId("ai-model-add")).ToBeEnabledAsync());
		try
		{
			await fixture.SetRoleAsync("ReadOnly");
			await WithPageAsync(async page =>
			{
				await AssertExistingConfigurationAsync(page);
				await Assertions.Expect(Registry(page)).ToHaveCountAsync(0);
			});
		}
		finally
		{
			await fixture.SetRoleAsync("Admin");
		}
	}

	[Fact]
	public async Task ProcessManagerCanReadConnectionsAndBindingsWithoutWriteControls()
	{
		var name = Unique("Lesesicht");
		await WithPageAsync(page => RegisterAsync(page, name, "lesemodell"));
		try
		{
			await fixture.SetRoleAsync("ProcessManager");
			await WithPageAsync(async page =>
			{
				var section = Registry(page);
				await Assertions.Expect(Row(page, name)).ToContainTextAsync("lesemodell");
				await Assertions.Expect(section.GetByRole(AriaRole.Button)).ToHaveCountAsync(0);
				await Assertions.Expect(section.GetByTestId("ai-model-local-only")).ToBeDisabledAsync();
				var selections = section.GetByTestId("ai-model-binding-select");
				await Assertions.Expect(selections).ToHaveCountAsync(3);
				foreach (var select in await selections.AllAsync())
				{
					await Assertions.Expect(select).ToBeDisabledAsync();
				}
			});
		}
		finally
		{
			await fixture.SetRoleAsync("Admin");
		}
	}

	private static async Task AssertExistingConfigurationAsync(IPage page)
	{
		await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Configuration", Exact = true })).ToBeVisibleAsync();
		await Assertions.Expect(page.GetByText("Runtime configuration is read-only in Studio", new() { Exact = false })).ToBeVisibleAsync();
		await Assertions.Expect(page.GetByText("Engine capabilities", new() { Exact = true })).ToBeVisibleAsync();
		await Assertions.Expect(page.GetByText("Durable persistence:", new() { Exact = false })).ToBeVisibleAsync();
	}
}
