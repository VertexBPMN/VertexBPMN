using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;

namespace VertexBPMN.Tests.Integration.Mcp;

public sealed class McpHostAcceptanceTests(McpHostFixture host) : IClassFixture<McpHostFixture>
{
	[Theory]
	[InlineData("anonymous", HttpStatusCode.Unauthorized)]
	[InlineData("expired", HttpStatusCode.Unauthorized)]
	[InlineData("worker", HttpStatusCode.Forbidden)]
	public async Task BothTransportsRequireAValidAuthorizedIdentity(string identity, HttpStatusCode expected)
	{
		var ct = TestContext.Current.CancellationToken;
		var token = identity switch
		{
			"expired" => host.Token("alpha", "ProcessManager", DateTime.UtcNow.AddMinutes(-10)),
			"worker" => host.Token("alpha", "ExternalTaskWorker"),
			_ => null
		};
		using var client = new HttpClient { BaseAddress = host.AdapterUrl };
		if (token is not null)
		{
			client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
		}
		using var response = await client.PostAsJsonAsync("mcp/jsonrpc", Request("bpmn.listProcesses"), ct);
		Assert.Equal(expected, response.StatusCode);
		using var socket = new ClientWebSocket();
		socket.Options.CollectHttpResponseDetails = true;
		if (token is not null)
		{
			socket.Options.SetRequestHeader("Authorization", $"Bearer {token}");
		}
		await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(host.SocketUrl, ct));
		Assert.Equal(expected, socket.HttpStatusCode);
	}

	[Theory]
	[InlineData("http")]
	[InlineData("ws")]
	public async Task TenantAndRoleApplyToEveryProcessOperation(string transport)
	{
		var ct = TestContext.Current.CancellationToken;
		var key = $"mcp-{transport}";
		var otherKey = $"other-{transport}";
		var owner = host.Token("alpha", "ProcessManager");
		var foreign = host.Token("beta", "ProcessManager");
		var reader = host.Token("alpha", "ReadOnly");
		await host.DeployAsync(key, "alpha", ct);
		await host.DeployAsync(otherKey, "beta", ct);
		var catalogs = await Task.WhenAll(
			CallAsync(transport, owner, Request("bpmn.listProcesses"), ct),
			CallAsync(transport, foreign, Request("bpmn.listProcesses"), ct));
		Assert.Contains(catalogs[0].GetProperty("result").EnumerateArray(), p => p.GetString() == key);
		Assert.DoesNotContain(catalogs[0].GetProperty("result").EnumerateArray(), p => p.GetString() == otherKey);
		Assert.Contains(catalogs[1].GetProperty("result").EnumerateArray(), p => p.GetString() == otherKey);
		Assert.DoesNotContain(catalogs[1].GetProperty("result").EnumerateArray(), p => p.GetString() == key);

		var start = Request("bpmn.startInstance", new { processKey = key, variables = new { amount = 42 } });
		AssertError(await CallAsync(transport, reader, start, ct), -32003);
		var started = await CallAsync(transport, owner, start, ct);
		var instanceId = started.GetProperty("result").GetProperty("instanceId").GetString();
		Assert.True(Guid.TryParse(instanceId, out _));
		var state = Request("bpmn.getInstanceState", new { instanceId });
		Assert.True((await CallAsync(transport, reader, state, ct)).TryGetProperty("result", out _));
		var subscribe = Request("bpmn.instanceEvent", new { instanceId });
		var complete = Request("bpmn.sendInstanceEvent", new { instanceId, type = "release" });
		foreach (var operation in new[] { state, subscribe, complete })
		{
			AssertError(await CallAsync(transport, foreign, operation, ct), -32004);
		}
		AssertError(await CallAsync(transport, reader, complete, ct), -32003);
		Assert.Equal("event sent", (await CallAsync(transport, owner, complete, ct)).GetProperty("result").GetString());
		Assert.Equal("Completed", (await CallAsync(transport, reader, state, ct)).GetProperty("result").GetProperty("state").GetString());
		AssertError(await CallAsync(transport, owner, complete, ct), -32004);
		await AssertSubscriptionAsync(reader, subscribe, instanceId, ct);
	}

	private async Task AssertSubscriptionAsync(string reader, JsonElement subscribe, string? instanceId, CancellationToken ct)
	{
		var history = await CallAsync("http", reader, subscribe, ct);
		var events = history.GetProperty("result").GetProperty("events").EnumerateArray().ToArray();
		Assert.NotEmpty(events);
		Assert.All(events, item => Assert.Equal(instanceId, item.GetProperty("instanceId").GetString()));
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
		timeout.CancelAfter(TimeSpan.FromSeconds(15));
		using var subscription = await OpenAsync(reader, timeout.Token);
		await SendAsync(subscription, subscribe, timeout.Token);
		Assert.Equal("subscribed", (await ReadAsync(subscription, timeout.Token)).GetProperty("result").GetString());
		var observed = await ReadAsync(subscription, timeout.Token);
		Assert.Contains(events, item => item.GetProperty("id").ToString() == observed.GetProperty("id").ToString());
		Assert.Equal(instanceId, observed.GetProperty("instanceId").GetString());
		await subscription.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, timeout.Token);
	}

	private static JsonElement Request(string method, object? parameters = null) =>
		JsonSerializer.SerializeToElement(new { jsonrpc = "2.0", id = 1, method, @params = parameters });

	[Fact]
	public async Task DisconnectReleasesEachPendingHistoryRead()
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(30));
		var ct = timeout.Token;
		const string key = "mcp-disconnect";
		var owner = host.Token("alpha", "ProcessManager");
		await host.DeployAsync(key, "alpha", ct);
		var started = await CallAsync("http", owner, Request("bpmn.startInstance", new { processKey = key }), ct);
		var id = started.GetProperty("result").GetProperty("instanceId").GetGuid();
		for (var attempt = 0; attempt < 3; attempt++)
		{
			var poll = host.ObserveNextPoll(id);
			using var socket = await OpenAsync(owner, ct);
			await SendAsync(socket, Request("bpmn.instanceEvent", new { instanceId = id }), ct);
			Assert.Equal("subscribed", (await ReadAsync(socket, ct)).GetProperty("result").GetString());
			await poll.Entered.Task.WaitAsync(ct);
			await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, ct);
			await poll.Closed.Task.WaitAsync(ct);
		}
	}

	private static void AssertError(JsonElement reply, int code) =>
		Assert.Equal(code, reply.GetProperty("error").GetProperty("code").GetInt32());

	private async Task<JsonElement> CallAsync(string transport, string token, JsonElement request, CancellationToken ct)
	{
		if (transport == "http")
		{
			using var client = new HttpClient { BaseAddress = host.AdapterUrl };
			client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
			using var response = await client.PostAsJsonAsync("mcp/jsonrpc", request, ct);
			response.EnsureSuccessStatusCode();
			return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
		}
		using var socket = await OpenAsync(token, ct);
		await SendAsync(socket, request, ct);
		var result = await ReadAsync(socket, ct);
		await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, string.Empty, ct);
		return result;
	}

	private async Task<ClientWebSocket> OpenAsync(string token, CancellationToken ct)
	{
		var socket = new ClientWebSocket();
		try
		{
			socket.Options.SetRequestHeader("Authorization", $"Bearer {token}");
			await socket.ConnectAsync(host.SocketUrl, ct);
			return socket;
		}
		catch
		{
			socket.Dispose();
			throw;
		}
	}

	private static Task SendAsync(ClientWebSocket socket, JsonElement message, CancellationToken ct) =>
		socket.SendAsync(new ArraySegment<byte>(JsonSerializer.SerializeToUtf8Bytes(message)), WebSocketMessageType.Text, true, ct);

	private static async Task<JsonElement> ReadAsync(ClientWebSocket socket, CancellationToken ct)
	{
		await using var message = new MemoryStream();
		var buffer = new byte[4096];
		ValueWebSocketReceiveResult frame;
		do
		{
			frame = await socket.ReceiveAsync(buffer.AsMemory(), ct);
			Assert.Equal(WebSocketMessageType.Text, frame.MessageType);
			await message.WriteAsync(buffer.AsMemory(0, frame.Count), ct);
		} while (!frame.EndOfMessage);
		message.Position = 0;
		using var document = await JsonDocument.ParseAsync(message, cancellationToken: ct);
		return document.RootElement.Clone();
	}
}
