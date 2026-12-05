using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Koan.Data.AdapterSurface.TestKit;

/// <summary>Keeps every warning a host logs, with its structured state.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<Entry> _warnings = new();

    public IReadOnlyList<Entry> Warnings => _warnings.ToArray();

    public ILogger CreateLogger(string categoryName) => new Logger(this);

    public void Dispose() { }

    public sealed record Entry(string Message, IReadOnlyDictionary<string, object?> State);

    private sealed class Logger(CapturingLoggerProvider owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
                foreach (var pair in pairs) values.TryAdd(pair.Key, pair.Value);
            owner._warnings.Enqueue(new Entry(formatter(state, exception), values));
        }
    }
}
