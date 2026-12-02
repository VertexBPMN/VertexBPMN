using System.Text;
using Microsoft.Playwright;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

[Trait("Category", "LocalUiAcceptance")]
public sealed class N8nImportReportTests(StudioUiTestHost host) : IClassFixture<StudioUiTestHost>
{
	private const string AllMigrated = """{"nodes":[{"name":"Begin","type":"n8n-nodes-base.manualTrigger"}]}""";
	private const string Mixed = """
		{"nodes":[{"name":"Begin","type":"n8n-nodes-base.manualTrigger"},
		{"name":"Fields","type":"n8n-nodes-base.set"},{"name":"Script","type":"n8n-nodes-base.code"}],
		"connections":{"Begin":{"main":[[{"node":"Fields"}]]},"Fields":{"main":[[{"node":"Script"}]]}}}
		""";

	[Theory]
	[InlineData(Mixed, "NeedsReview 1", "Unsupported 1")]
	[InlineData(AllMigrated, "NeedsReview 0", "Unsupported 0")]
	public async Task UploadShowsDispositionCountsCodesAndMessages(string source, string review, string unsupported)
	{
		await using var context = await host.Browser.NewContextAsync();
		var page = await OpenAsync(context);
		await UploadAsync(page, source);
		var report = page.GetByTestId("n8n-import-report");
		foreach (var expected in new[] { "Migrated 1", review, unsupported, "N8N_MANUAL_START", "Mapped to a manual start event." })
		{
			await Assertions.Expect(report).ToContainTextAsync(expected);
		}
		if (source == Mixed)
		{
			await Assertions.Expect(report).ToContainTextAsync("N8N_SET_FIELDS");
			await Assertions.Expect(report).ToContainTextAsync("N8N_CODE_UNSUPPORTED");
		}
		await Assertions.Expect(page.GetByTestId("bpmn-modeler-shell").Locator(".djs-shape[data-element-id='n8n_Begin']").First).ToBeVisibleAsync();
	}

	[Fact]
	public async Task InvalidUploadDisplaysBadRequestAndClearsPreviousReport()
	{
		await using var context = await host.Browser.NewContextAsync();
		var page = await OpenAsync(context);
		await UploadAsync(page, AllMigrated);
		await Assertions.Expect(page.GetByTestId("n8n-import-report")).ToBeVisibleAsync();
		await UploadAsync(page, "{");
		await Assertions.Expect(page.GetByTestId("n8n-import-error")).ToContainTextAsync("HTTP 400");
		await Assertions.Expect(page.GetByTestId("n8n-import-report")).ToHaveCountAsync(0);
		await Assertions.Expect(page.GetByTestId("bpmn-modeler-shell").Locator(".djs-shape[data-element-id='n8n_Begin']").First).ToBeVisibleAsync();
	}

	[Theory]
	[InlineData("file")]
	[InlineData("tenant")]
	public async Task DelayedImportCannotReplaceNewDocumentOrTenant(string change)
	{
		await using var context = await host.Browser.NewContextAsync();
		var page = await OpenAsync(context);
		var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		host.BeforeN8nImportAsync = cancellationToken =>
		{
			entered.TrySetResult();
			return release.Task.WaitAsync(cancellationToken);
		};
		try
		{
			await UploadAsync(page, AllMigrated);
			await entered.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
			var shapeId = "StartEvent_1";
			if (change == "file")
			{
				var template = Path.Combine(AppContext.BaseDirectory, "../../../../../src/VertexBPMN.Studio/wwwroot/data/DefaultBpmn.xml");
				var xml = await File.ReadAllTextAsync(template, TestContext.Current.CancellationToken);
				shapeId = "Start_NewDocument";
				await page.GetByTestId("bpmn-import-file").SetInputFilesAsync(new FilePayload
				{
					Name = "document.bpmn",
					MimeType = "application/xml",
					Buffer = Encoding.UTF8.GetBytes(xml.Replace("StartEvent_1", shapeId, StringComparison.Ordinal))
				});
			}
			else
			{
				var tenant = page.GetByRole(AriaRole.Combobox, new() { Name = "Tenant", Exact = true });
				await tenant.ClickAsync();
				await page.GetByRole(AriaRole.Option, new() { Name = "Tenant B", Exact = true }).ClickAsync();
				await Assertions.Expect(tenant).ToContainTextAsync("Tenant B");
			}
			var currentShape = page.GetByTestId("bpmn-modeler-shell").Locator($".djs-shape[data-element-id='{shapeId}']").First;
			await Assertions.Expect(currentShape).ToBeVisibleAsync();
			var upload = page.Locator("label[for='n8n-import-file']");
			await Assertions.Expect(upload).ToHaveAttributeAsync("aria-busy", "true");
			release.TrySetResult();
			await Assertions.Expect(upload).ToHaveAttributeAsync("aria-busy", "false");
			await Assertions.Expect(currentShape).ToBeVisibleAsync();
			await Assertions.Expect(page.GetByTestId("n8n-import-report")).ToHaveCountAsync(0);
			await Assertions.Expect(page.GetByTestId("n8n-import-error")).ToHaveCountAsync(0);
		}
		finally
		{
			release.TrySetResult();
			host.BeforeN8nImportAsync = null;
		}
	}

	private async Task<IPage> OpenAsync(IBrowserContext context)
	{
		var page = await context.NewPageAsync();
		await page.GotoAsync(new Uri(host.BaseAddress, "bpmn-modeler").ToString());
		await page.GetByTestId("bpmn-modeler-shell").Locator(".djs-palette").First.WaitForAsync();
		return page;
	}

	private static Task UploadAsync(IPage page, string source) => page.GetByTestId("n8n-import-file").SetInputFilesAsync(
		new FilePayload { Name = "workflow.json", MimeType = "application/json", Buffer = Encoding.UTF8.GetBytes(source) });
}
