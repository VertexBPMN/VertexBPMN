using System.Buffers;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;

namespace VertexBPMN.McpAdapter;

internal static class McpWebSocket
{
	public static async Task RunAsync(WebSocket socket, McpServer server, ClaimsPrincipal user, CancellationTokenSource connection)
	{
		using var sendGate = new SemaphoreSlim(1, 1);
		await RunConnectionAsync(socket, server, user, connection, sendGate);
	}

	private static async Task RunConnectionAsync(WebSocket socket, McpServer server, ClaimsPrincipal user,
		CancellationTokenSource connection, SemaphoreSlim sendGate)
	{
		CancellationTokenSource? subscription = null;
		var streamTask = Task.CompletedTask;
		WebSocketCloseStatus? closeStatus = null;
		try
		{
			while (socket.State == WebSocketState.Open)
			{
				var message = await ReceiveTextAsync(socket, connection.Token);
				if (message.Text is null)
				{
					closeStatus = message.CloseStatus;
					break;
				}

				var response = await server.HandleJsonRpcAsync(message.Text, user, allowStreaming: true, connection.Token);
				if (response.Events is not null)
				{
					var previous = subscription;
					subscription = null;
					await StopSubscriptionAsync(previous, streamTask);
				}

				await SendJsonAsync(socket, response.Payload, sendGate, connection.Token);
				if (response.Events is not null)
				{
					subscription = CancellationTokenSource.CreateLinkedTokenSource(connection.Token);
					streamTask = SendEventsAsync(socket, response.Events, sendGate, connection, subscription.Token);
				}
			}
		}
		finally
		{
			await StopSubscriptionAsync(subscription, streamTask);
		}

		if (closeStatus.HasValue)
		{
			await socket.CloseOutputAsync(closeStatus.Value, null, connection.Token);
		}
	}

	private static async Task StopSubscriptionAsync(CancellationTokenSource? subscription, Task streamTask)
	{
		if (subscription is null)
		{
			return;
		}

		try
		{
			await subscription.CancelAsync();
			await streamTask;
		}
		finally
		{
			subscription.Dispose();
		}
	}

	private static async Task SendEventsAsync(WebSocket socket, IAsyncEnumerable<JsonElement> events,
		SemaphoreSlim sendGate, CancellationTokenSource connection, CancellationToken cancellationToken)
	{
		try
		{
			await foreach (var item in events.WithCancellation(cancellationToken))
			{
				await SendJsonAsync(socket, item, sendGate, cancellationToken);
			}
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			// The subscription was replaced or disconnected.
		}
		catch
		{
			await connection.CancelAsync();
			throw;
		}
	}

	private static async Task SendJsonAsync(WebSocket socket, JsonElement payload, SemaphoreSlim sendGate, CancellationToken cancellationToken)
	{
		await sendGate.WaitAsync(cancellationToken);
		try
		{
			await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(payload).AsMemory(), WebSocketMessageType.Text, true, cancellationToken);
		}
		finally
		{
			sendGate.Release();
		}
	}

	private static async Task<(string? Text, WebSocketCloseStatus? CloseStatus)> ReceiveTextAsync(WebSocket socket, CancellationToken cancellationToken)
	{
		var bytes = new ArrayBufferWriter<byte>();
		while (true)
		{
			var chunk = Math.Min(4096, Program.MaxRpcRequestBytes - bytes.WrittenCount + 1);
			var frame = await socket.ReceiveAsync(bytes.GetMemory(chunk)[..chunk], cancellationToken);
			if (frame.MessageType == WebSocketMessageType.Close)
			{
				return (null, WebSocketCloseStatus.NormalClosure);
			}

			if (frame.MessageType != WebSocketMessageType.Text)
			{
				return (null, WebSocketCloseStatus.InvalidMessageType);
			}

			bytes.Advance(frame.Count);
			if (bytes.WrittenCount > Program.MaxRpcRequestBytes)
			{
				return (null, WebSocketCloseStatus.MessageTooBig);
			}

			if (frame.EndOfMessage)
			{
				return (Encoding.UTF8.GetString(bytes.WrittenSpan), null);
			}
		}
	}
}
