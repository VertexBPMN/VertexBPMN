using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using VertexBPMN.Application.Connectors;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Engine;
using VertexBPMN.Infrastructure.AiModels;
using VertexBPMN.Infrastructure.Persistence.Services;

namespace VertexBPMN.Tests.Modeling;

public sealed partial class AiModelProviderClientTests
{
	[Theory]
	[InlineData("unauthorized", AiModelProviderFailure.Authentication)]
	[InlineData("rate-limit", AiModelProviderFailure.RateLimit)]
	[InlineData("server-error", AiModelProviderFailure.ProviderError)]
	[InlineData("malformed-response", AiModelProviderFailure.InvalidResponse)]
	[InlineData("echoed-key", AiModelProviderFailure.InvalidResponse)]
	[InlineData("credential-storage", AiModelProviderFailure.Authentication)]
	[InlineData("network", AiModelProviderFailure.Network)]
	public async Task FactoryKeepsCredentialAndPromptCanariesOutOfFailuresAndTraceLogsAsync(string scenario, AiModelProviderFailure expected)
	{
		var key = Guid.NewGuid().ToString("N");
		var prompt = Guid.NewGuid().ToString("N");
		var providerDiagnostic = $"{key} {prompt}";
		var credentials = Credentials(() => key);
		var config = new ConfigurationBuilder().Build();
		using var logs = new CaptureLogs();
		var services = new ServiceCollection();
		services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
		services.AddEngineServices(config);
		services.AddSingleton(credentials.Object);
		var network = new Mock<IConnectorNetworkTransport>(MockBehavior.Strict);
		services.AddSingleton(network.Object);
		using var exchange = new Exchange((_, _) => Task.FromResult(scenario switch
		{
			"unauthorized" => Reply(HttpStatusCode.Unauthorized, providerDiagnostic),
			"rate-limit" => Reply(HttpStatusCode.TooManyRequests, providerDiagnostic),
			"server-error" => Reply(HttpStatusCode.InternalServerError, providerDiagnostic),
			"malformed-response" => Reply(HttpStatusCode.OK, providerDiagnostic),
			"echoed-key" => Reply(HttpStatusCode.OK, SuccessBody(OpenAi, providerDiagnostic)),
			_ => throw new InvalidOperationException("Unerwarteter HTTP-Aufruf.")
		}));
		if (scenario == "network")
		{
			// Exercise the real keyed HTTP transport up to the socket boundary.
			network.Setup(transport => transport.ResolveAsync("api.openai.com", It.IsAny<CancellationToken>()))
				.ReturnsAsync([IPAddress.Parse("8.8.8.8")]);
			network.Setup(transport => transport.ConnectAsync(It.IsAny<IPEndPoint>(), It.IsAny<CancellationToken>()))
				.ThrowsAsync(new IOException(providerDiagnostic));
		}
		else
		{
			services.AddKeyedSingleton<HttpClient>("ApiKey", (_, _) => new HttpClient(exchange, disposeHandler: false));
		}
		if (scenario == "credential-storage")
		{
			credentials.Setup(service => service.ResolveSecretAsync(Tenant, CredentialId, "apiKey", It.IsAny<CancellationToken>()))
				.ThrowsAsync(new CredentialProtectionException(providerDiagnostic, new InvalidOperationException(providerDiagnostic)));
		}
		await using var provider = services.BuildServiceProvider();
		await using var scope = provider.CreateAsyncScope();
		var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("CanaryTest");
		logger.LogTrace("Trace-Aufzeichnung aktiv");
		var adapter = scope.ServiceProvider.GetRequiredService<AiModelProviderFactory>().Create(Connection(OpenAi));

		var error = await Assert.ThrowsAsync<AiModelProviderException>(() => adapter.CompleteAsync(Instructions, prompt, Token));
		Assert.Equal(expected, error.Failure);
		Assert.Null(error.InnerException);
		Assert.False(ContainsCanary(error.ToString()));
		Assert.Contains("Trace-Aufzeichnung aktiv", logs.Entries, StringComparer.Ordinal);
		var leakedValues = logs.Entries.Count(ContainsCanary);
		Assert.Equal(0, leakedValues);
		Assert.Equal(scenario is "credential-storage" or "network" ? 0 : 1, exchange.Calls);
		if (scenario == "network")
		{
			network.Verify(transport => transport.ConnectAsync(It.IsAny<IPEndPoint>(), It.IsAny<CancellationToken>()), Times.Once);
		}

		bool ContainsCanary(string value) => value.Contains(key, StringComparison.Ordinal) || value.Contains(prompt, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ReadsTheCurrentKeyForEveryCallWithoutChangingDefaultHeadersAsync()
	{
		var currentKey = Guid.NewGuid().ToString("N");
		var credentials = Credentials(() => currentKey);
		using var exchange = new Exchange((request, _) =>
		{
			AssertMatchingSecret(currentKey, request.Headers.Authorization?.Parameter);
			return Task.FromResult(Reply(HttpStatusCode.OK, SuccessBody(OpenAi, "ok")));
		});
		using var http = new HttpClient(exchange);
		var adapter = Adapter(Connection(OpenAi), http, credentials.Object);
		Assert.Equal("ok", await adapter.CompleteAsync(Instructions, Description, Token));
		currentKey = Guid.NewGuid().ToString("N");
		Assert.Equal("ok", await adapter.CompleteAsync(Instructions, Description, Token));
		Assert.Null(http.DefaultRequestHeaders.Authorization);
		credentials.Verify(service => service.ResolveSecretAsync(Tenant, CredentialId, "apiKey", It.IsAny<CancellationToken>()), Times.Exactly(2));
		Assert.Equal(2, exchange.Calls);
	}

	[Theory]
	[InlineData("foreign-tenant", CredentialId, "ai-model-api-key")]
	[InlineData(Tenant, "unrelated-credential", "ai-model-api-key")]
	[InlineData(Tenant, CredentialId, "oauth2")]
	public async Task MismatchedCredentialMetadataPreventsSecretResolutionAndTransmissionAsync(string tenant, string id, string type)
	{
		var credentials = new Mock<ICredentialService>(MockBehavior.Strict);
		var metadata = new CredentialMetadata(id, tenant, "Test", type, null, ["apiKey"], DateTime.UnixEpoch, DateTime.UnixEpoch, null);
		credentials.Setup(service => service.GetAsync(Tenant, CredentialId, It.IsAny<CancellationToken>())).ReturnsAsync(metadata);
		using var exchange = new Exchange((_, _) => throw new InvalidOperationException("Unerwarteter HTTP-Aufruf."));
		using var http = new HttpClient(exchange);
		var adapter = Adapter(Connection(OpenAi), http, credentials.Object);
		var error = await Assert.ThrowsAsync<AiModelProviderException>(() => adapter.CompleteAsync(Instructions, Description, Token));
		Assert.Equal(AiModelProviderFailure.Authentication, error.Failure);
		credentials.Verify(service => service.GetAsync(Tenant, CredentialId, It.IsAny<CancellationToken>()), Times.Once);
		credentials.VerifyNoOtherCalls();
		Assert.Equal(0, exchange.Calls);
	}

	private static void AssertMatchingSecret(string expected, string? actual)
	{
		// xUnit diagnostics must never print either header value, even on a regression.
		var matches = string.Equals(expected, actual, StringComparison.Ordinal);
		Assert.True(matches, "Unerwarteter Testschlüssel im Autorisierungsheader.");
	}

	private sealed class CaptureLogs : ILoggerProvider, ILogger
	{
		internal ConcurrentQueue<string> Entries { get; } = new();
		public ILogger CreateLogger(string categoryName) => this;
		public IDisposable? BeginScope<TState>(TState state) where TState : notnull
		{
			Entries.Enqueue(state.ToString() ?? string.Empty);
			return null;
		}
		public bool IsEnabled(LogLevel logLevel) => true;
		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
		{
			Entries.Enqueue(formatter(state, exception));
			if (exception is not null)
			{
				Entries.Enqueue(exception.ToString());
			}
			if (state is IEnumerable<KeyValuePair<string, object?>> properties)
			{
				foreach (var property in properties)
				{
					Entries.Enqueue(property.Value?.ToString() ?? string.Empty);
				}
			}
		}
		public void Dispose() { }
	}
}
