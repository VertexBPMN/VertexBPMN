using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace VertexBPMN.Tests.Integration.Mcp;

public sealed class McpClientWebSocketTests
{
	[Fact]
	public async Task ConnectWebSocketReadsFragmentedUtf8EventAndAcknowledgesClose()
	{
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		deadline.CancelAfter(TimeSpan.FromSeconds(20));
		var text = new string('x', 5000) + "€";
		var payload = Encoding.UTF8.GetBytes("{\"value\":\"" + text + "\"}");
		var closeStatus = new TaskCompletionSource<WebSocketCloseStatus?>(TaskCreationOptions.RunContinuationsAsynchronously);
		await using var app = CreateApp(async context =>
		{
			using var socket = await context.WebSockets.AcceptWebSocketAsync();
			await ReceiveSubscriptionAsync(socket, deadline.Token);
			// End the first fragment after the first byte of the multibyte euro character.
			var split = payload.Length - 4;
			await socket.SendAsync(payload.AsMemory(0, split), WebSocketMessageType.Text, false, deadline.Token);
			await socket.SendAsync(payload.AsMemory(split), WebSocketMessageType.Text, true, deadline.Token);
			await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, deadline.Token);
			closeStatus.TrySetResult(socket.CloseStatus);
		});

		await app.StartAsync(deadline.Token);
		using var client = new McpClient.McpClient(app.Urls.Single() + "/http-tenant");
		var events = new List<JsonElement>();
		await client.ConnectWebSocketAsync("instance", onEvent: events.Add, cancellationToken: deadline.Token);

		Assert.Equal(text, Assert.Single(events).GetProperty("value").GetString());
		Assert.Equal(WebSocketCloseStatus.NormalClosure, await closeStatus.Task.WaitAsync(deadline.Token));
	}

	[Fact]
	public async Task ConnectWebSocketRejectsOversizeMessageBeforeParsing()
	{
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		deadline.CancelAfter(TimeSpan.FromSeconds(20));
		var closeStatus = new TaskCompletionSource<WebSocketCloseStatus?>(TaskCreationOptions.RunContinuationsAsynchronously);
		await using var app = CreateApp(async context =>
		{
			using var socket = await context.WebSockets.AcceptWebSocketAsync();
			await ReceiveSubscriptionAsync(socket, deadline.Token);
			var oversized = new byte[(1024 * 1024) + 1];
			Array.Fill(oversized, (byte)'x');
			await socket.SendAsync(oversized.AsMemory(), WebSocketMessageType.Text, true, deadline.Token);
			var response = await socket.ReceiveAsync(new ArraySegment<byte>(new byte[256]), deadline.Token);
			closeStatus.TrySetResult(response.CloseStatus);
		});

		await app.StartAsync(deadline.Token);
		using var client = new McpClient.McpClient(app.Urls.Single() + "/http-tenant");
		await Assert.ThrowsAsync<InvalidDataException>(() => client.ConnectWebSocketAsync("instance", cancellationToken: deadline.Token));
		Assert.Equal(WebSocketCloseStatus.MessageTooBig, await closeStatus.Task.WaitAsync(deadline.Token));
	}

	private static WebApplication CreateApp(RequestDelegate handler)
	{
		var builder = WebApplication.CreateSlimBuilder();
		builder.WebHost.UseUrls("http://127.0.0.1:0");
		builder.Logging.ClearProviders();
		var app = builder.Build();
		app.UseWebSockets();
		app.MapGet("/http-tenant/mcp/ws", handler);
		return app;
	}

	private static async Task ReceiveSubscriptionAsync(WebSocket socket, CancellationToken cancellationToken)
	{
		var buffer = new byte[512];
		var received = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
		using var request = JsonDocument.Parse(buffer.AsMemory(0, received.Count));
		Assert.Equal("bpmn.instanceEvent", request.RootElement.GetProperty("method").GetString());
	}
}
