using System.Runtime.ExceptionServices;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using VertexBPMN.Studio.Components.Pages;
using VertexBPMN.Studio.Services;

namespace VertexBPMN.Tests.Studio;

public sealed class DashboardAutoRefreshTests
{
	[Fact]
	public async Task TimerRefreshRunsOnTheDispatcherAndStopsWhenLeavingTheDashboard()
	{
		var dispatcher = Dispatcher.CreateDefault();
		var refreshed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		var loads = 0;
		var tasks = new Mock<ITaskService>();
		tasks.Setup(service => service.GetTasksAsync(It.IsAny<string?>())).Returns(() =>
		{
			if (Interlocked.Increment(ref loads) == 2)
			{
				refreshed.SetResult(dispatcher.CheckAccess());
			}
			return Task.FromResult(Enumerable.Empty<StudioUserTask>());
		});

		var interval = TimeSpan.FromMinutes(5);
		Action? tick = null;
		var timer = new Mock<ITimer>();
		var clock = new Mock<TimeProvider>();
		clock.Setup(provider => provider.CreateTimer(It.IsAny<TimerCallback>(), It.IsAny<object?>(), interval, interval))
			.Callback<TimerCallback, object?, TimeSpan, TimeSpan>((callback, state, _, _) => tick = () => callback(state))
			.Returns(timer.Object);

		await using var services = new ServiceCollection()
			.AddLogging()
			.AddSingleton(clock.Object)
			.AddSingleton(tasks.Object)
			.AddSingleton(Mock.Of<IWorkflowService>())
			.AddSingleton(Mock.Of<IRepositoryService>())
			.AddSingleton(Mock.Of<IHistoryService>())
			.AddSingleton<ActiveEngineService>()
			.AddSingleton<StudioTenantContext>()
			.BuildServiceProvider();
		await using var renderer = new DashboardRenderer(services, dispatcher);
		var componentId = await dispatcher.InvokeAsync(renderer.ShowDashboardAsync);

		Assert.Equal(1, loads);
		Assert.NotNull(tick);
		Assert.False(dispatcher.CheckAccess());
		tick();
		Assert.True(await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

		await dispatcher.InvokeAsync(() =>
		{
			renderer.RemoveDashboard(componentId);
			services.GetRequiredService<StudioTenantContext>().SetTenant("another-tenant");
			services.GetRequiredService<ActiveEngineService>().ActiveEngineId = "another-engine";
		});
		timer.Verify(handle => handle.Dispose(), Times.Once);
		// A timer callback can already be queued when the component is removed.
		tick();
		await dispatcher.InvokeAsync(() => Assert.Equal(2, loads));
	}

	private sealed class Dashboard : Home
	{
		// Exercise the real component lifecycle independently of MudBlazor's browser services.
		protected override void BuildRenderTree(RenderTreeBuilder __builder) => __builder.AddContent(0, "Dashboard");
	}

#pragma warning disable BL0006 // Hosting an interactive component in a unit test requires the render-tree API.
	private sealed class DashboardRenderer(IServiceProvider services, Dispatcher dispatcher) : Renderer(services, NullLoggerFactory.Instance)
	{
		public override Dispatcher Dispatcher => dispatcher;
		protected override RendererInfo RendererInfo { get; } = new("Test", isInteractive: true);

		internal async Task<int> ShowDashboardAsync()
		{
			var id = AssignRootComponentId(InstantiateComponent(typeof(Dashboard)));
			await RenderRootComponentAsync(id);
			return id;
		}

		internal void RemoveDashboard(int id) => RemoveRootComponent(id);
		protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;
		protected override void HandleException(Exception exception) => ExceptionDispatchInfo.Throw(exception);
	}
#pragma warning restore BL0006
}
