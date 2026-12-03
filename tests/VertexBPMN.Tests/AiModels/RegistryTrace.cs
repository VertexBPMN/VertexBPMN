using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace VertexBPMN.Tests.AiModels;

internal sealed class RegistryTrace : ILoggerProvider, ILogger
{
	internal ConcurrentQueue<string>? Entries { get; set; }
	public ILogger CreateLogger(string categoryName) => this;
	public IDisposable? BeginScope<TState>(TState state) where TState : notnull
	{
		Entries?.Enqueue(state.ToString() ?? string.Empty);
		return null;
	}
	public bool IsEnabled(LogLevel logLevel) => Entries is not null;
	public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
	{
		var entries = Entries;
		if (entries is null)
		{
			return;
		}
		entries.Enqueue(formatter(state, exception));
		if (exception is not null)
		{
			entries.Enqueue(exception.ToString());
		}
		if (state is IEnumerable<KeyValuePair<string, object?>> properties)
		{
			foreach (var property in properties)
			{
				entries.Enqueue(property.Value?.ToString() ?? string.Empty);
			}
		}
	}
	public void Dispose() { }
}
