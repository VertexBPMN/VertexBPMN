using System.Net;
using System.Net.Http.Headers;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Infrastructure.AiModels;

namespace VertexBPMN.Tests.Modeling;

public sealed partial class AiModelProviderClientTests
{
	public static TheoryData<string, HttpStatusCode, AiModelProviderFailure> StatusCodes =>
		new(from protocol in new[] { Ollama, OpenAi, Anthropic }
			from status in new[]
			{
				(HttpStatusCode.Unauthorized, AiModelProviderFailure.Authentication),
				(HttpStatusCode.TooManyRequests, AiModelProviderFailure.RateLimit),
				(HttpStatusCode.ServiceUnavailable, AiModelProviderFailure.ProviderError),
				(HttpStatusCode.NotFound, AiModelProviderFailure.ModelNotFound)
			}
			select (protocol, status.Item1, status.Item2));

	[Theory]
	[MemberData(nameof(StatusCodes))]
	public async Task ClassifiesHttpErrorsWithoutReplayingTheRequestAsync(string protocol, HttpStatusCode status, AiModelProviderFailure expected)
	{
		var interval = TimeSpan.FromSeconds(7);
		using var exchange = new Exchange((_, _) => Task.FromResult(RetryResponse(status, interval)));
		using var http = new HttpClient(exchange);
		var adapter = Adapter(Connection(protocol), http);
		var error = await Assert.ThrowsAsync<AiModelProviderException>(() => adapter.CompleteAsync(Instructions, Description, Token));
		Assert.Equal(expected, error.Failure);
		Assert.Equal(status == HttpStatusCode.TooManyRequests ? interval : null, error.RetryAfter);
		Assert.Equal(1, exchange.Calls);
	}

	private static HttpResponseMessage RetryResponse(HttpStatusCode status, TimeSpan interval)
	{
		var response = Reply(status, "untrusted diagnostic");
		response.Headers.RetryAfter = new RetryConditionHeaderValue(interval);
		return response;
	}

	[Theory]
	[MemberData(nameof(Protocols))]
	public async Task RejectsMalformedProviderResponsesAsync(string protocol)
	{
		using var exchange = new Exchange((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, "{")));
		using var http = new HttpClient(exchange);
		var adapter = Adapter(Connection(protocol), http);
		var error = await Assert.ThrowsAsync<AiModelProviderException>(() => adapter.CompleteAsync(Instructions, Description, Token));
		Assert.Equal(AiModelProviderFailure.InvalidResponse, error.Failure);
		Assert.Equal(1, exchange.Calls);
	}

	[Theory]
	[MemberData(nameof(Protocols))]
	public async Task StructuredCompletionRejectsInvalidJsonInAValidEnvelopeAsync(string protocol)
	{
		using var exchange = new Exchange((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, SuccessBody(protocol, "not json"))));
		using var http = new HttpClient(exchange);
		var adapter = Adapter(Connection(protocol), http);
		var error = await Assert.ThrowsAsync<AiModelProviderException>(() => adapter.CompleteJsonAsync(Instructions, Description, Token));
		Assert.Equal(AiModelProviderFailure.InvalidResponse, error.Failure);
		Assert.Equal(1, exchange.Calls);
	}

	[Theory]
	[MemberData(nameof(Protocols))]
	public async Task CapsResponseSizeBeforeParsingAsync(string protocol)
	{
		const int maximum = 128;
		using var exchange = new Exchange((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, SuccessBody(protocol, new string('x', maximum)))));
		using var http = new HttpClient(exchange);
		var adapter = Adapter(Connection(protocol), http, options: new ModelingOptions { MaxResponseBytes = maximum });
		var error = await Assert.ThrowsAsync<AiModelProviderException>(() => adapter.CompleteAsync(Instructions, Description, Token));
		Assert.Equal(AiModelProviderFailure.ResponseTooLarge, error.Failure);
		Assert.Equal(1, exchange.Calls);
	}

	[Theory]
	[InlineData(Ollama, 4, 9, 4)]
	[InlineData(OpenAi, 10, 3, 3)]
	[InlineData(Anthropic, 7, null, 7)]
	public async Task CancelsInflightRequestsAtTheShorterConfiguredDeadlineAsync(string protocol, int globalSeconds, int? connectionSeconds, int expected)
	{
		var clock = new ManualDeadlineClock();
		using var exchange = new Exchange((_, token) =>
		{
			clock.Expire();
			token.ThrowIfCancellationRequested();
			throw new InvalidOperationException("Die Frist hat den laufenden Aufruf nicht abgebrochen.");
		});
		using var http = new HttpClient(exchange);
		var connection = Connection(protocol);
		connection.TimeoutSeconds = connectionSeconds;
		var adapter = Adapter(connection, http, options: new ModelingOptions { GenerationTimeout = TimeSpan.FromSeconds(globalSeconds) }, clock: clock);
		var error = await Assert.ThrowsAsync<AiModelProviderException>(() => adapter.CompleteAsync(Instructions, Description, Token));
		Assert.Equal(AiModelProviderFailure.Timeout, error.Failure);
		Assert.Equal(TimeSpan.FromSeconds(expected), clock.DueTime);
		Assert.Equal(1, exchange.Calls);
	}

	[Theory]
	[MemberData(nameof(Protocols))]
	public async Task CapsDiagnosticProbesAtTenSecondsAsync(string protocol)
	{
		var clock = new ManualDeadlineClock();
		using var exchange = new Exchange((_, _) => Task.FromResult(Reply(HttpStatusCode.OK, SuccessBody(protocol, "ok"))));
		using var http = new HttpClient(exchange);
		await Adapter(Connection(protocol), http, clock: clock).ProbeAsync(Token);
		Assert.Equal(TimeSpan.FromSeconds(10), clock.DueTime);
	}

	[Theory]
	[MemberData(nameof(Protocols))]
	public async Task CallerCancellationIsNotConvertedToAProviderTimeoutAsync(string protocol)
	{
		using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
		using var exchange = new Exchange(async (_, token) =>
		{
			await cancellation.CancelAsync();
			token.ThrowIfCancellationRequested();
			throw new InvalidOperationException("Der Abbruch des Aufrufers wurde nicht weitergegeben.");
		});
		using var http = new HttpClient(exchange);
		var adapter = Adapter(Connection(protocol), http);
		var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => adapter.CompleteAsync(Instructions, Description, cancellation.Token));
		Assert.Equal(cancellation.Token, error.CancellationToken);
		Assert.Equal(1, exchange.Calls);
	}

	private sealed class ManualDeadlineClock : TimeProvider
	{
		private Action? _expire;
		internal TimeSpan DueTime { get; private set; }

		public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
		{
			DueTime = dueTime;
			_expire = () => callback(state);
			return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
		}

		internal void Expire() => (_expire ?? throw new InvalidOperationException("Keine Anruffrist angelegt."))();
	}
}
