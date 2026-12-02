using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VertexBPMN.Application.Import;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Integration.Api;

[Collection("IntegratedApi")]
public sealed class N8nImportApiTests
{
	[Theory]
	[InlineData("size")]
	[InlineData("utf8")]
	[InlineData("nodes")]
	[InlineData("depth")]
	[InlineData("label")]
	[InlineData("edges")]
	public async Task RejectedInputReturnsSafeProblemDetails(string limit)
	{
		var ct = TestContext.Current.CancellationToken;
		await using var host = new CustomWebApplicationFactory().WithTestServices(services =>
			services.Configure<N8nImportLimits>(options =>
			{
				options.MaxBytes = 256;
				options.MaxConnections = 1;
				options.MaxLabelLength = 100;
				options.MaxNodes = 1;
				options.MaxDepth = limit == "depth" ? 5 : 64;
			}));
		using var client = host.CreateClient();
		var workflow = limit switch
		{
			"size" => """{"nodes":[{"name":"LABEL"}]}""".Replace("LABEL", new string('a', 256), StringComparison.Ordinal),
			"utf8" => """{"nodes":[{"name":"LABEL"}]}""".Replace("LABEL", new string('頁', 90), StringComparison.Ordinal),
			"label" => """{"nodes":[{"name":"LABEL"}]}""".Replace("LABEL", new string('x', 101), StringComparison.Ordinal),
			"edges" => """{"nodes":[{"name":"a"}],"connections":{"a":{"main":[[{"node":"a"},{"node":"a"}]]}}}""",
			"nodes" => """{"nodes":[{"name":"one"},{"name":"two"}]}""",
			"depth" => """{"nodes":[{"name":"one","parameters":{"a":{"b":{"c":1}}}}]}""",
			_ => throw new ArgumentOutOfRangeException(nameof(limit))
		};
		var before = await client.GetStringAsync("/api/repository", ct);
		using var response = await client.PostAsJsonAsync("/api/import/n8n", new { workflowJson = workflow, tenantId = "default" }, ct);
		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(ct);
		Assert.Equal(400, problem?.Status);
		Assert.Equal(before, await client.GetStringAsync("/api/repository", ct));
	}

	[Theory]
	[InlineData("header")]
	[InlineData("auth")]
	[InlineData("body")]
	[InlineData("credential")]
	[InlineData("code")]
	[InlineData("malformed")]
	public async Task SensitiveValuesStayOutOfResponsesAndLogs(string input)
	{
		var ct = TestContext.Current.CancellationToken;
		var canary = Guid.NewGuid().ToString("N");
		using var logs = new ImportLogs();
		await using var host = new CustomWebApplicationFactory().WithTestServices(s => s.AddSingleton<ILoggerProvider>(logs));
		using var client = host.CreateClient();
		object secret = input switch
		{
			"header" => new { headerParameters = new { parameters = new[] { new { name = "X-Test", value = canary } } } },
			"body" => new { jsonBody = canary },
			"auth" => new { authentication = canary },
			"code" => new { jsCode = canary },
			_ => new { }
		};
		var credentials = input == "credential" ? new { httpBasicAuth = new { id = canary, name = canary } } : null;
		var type = input == "code" ? "n8n-nodes-base.code" : "n8n-nodes-base.httpRequest";
		var workflow = input == "malformed" ? "{\"" + canary + "\":!"
			: JsonSerializer.Serialize(new { nodes = new[] { new { name = "test", type, parameters = secret, credentials } } });
		using var response = await client.PostAsJsonAsync("/api/import/n8n", new { workflowJson = workflow, tenantId = "default" }, ct);
		Assert.Equal(input == "malformed" ? HttpStatusCode.BadRequest : HttpStatusCode.OK, response.StatusCode);
		var text = await response.Content.ReadAsStringAsync(ct);
		Assert.False(text.Contains(canary, StringComparison.Ordinal), "Sensitive import value appeared in the HTTP response.");
		Assert.False(logs.Messages.Any(m => m.Contains(canary, StringComparison.Ordinal)), "Sensitive import value appeared in logs.");
	}

	private sealed class ImportLogs : ILoggerProvider, ILogger
	{
		public ConcurrentQueue<string> Messages { get; } = new();
		public ILogger CreateLogger(string categoryName) => this;
		public bool IsEnabled(LogLevel logLevel) => true;
		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
		public void Dispose() { }

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
			Func<TState, Exception?, string> formatter) => Messages.Enqueue(formatter(state, exception) + exception);
	}
}
