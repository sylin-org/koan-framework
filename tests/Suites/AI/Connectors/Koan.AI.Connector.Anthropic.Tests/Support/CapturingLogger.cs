using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.Anthropic.Tests.Support;

/// <summary>Records every formatted log line (and its exception text) so a spec can prove what never reaches a log.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    private readonly ConcurrentQueue<string> _lines = new();

    public IReadOnlyList<string> Lines => _lines.ToArray();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        var line = $"{logLevel}: {formatter(state, exception)}";
        if (exception is not null)
        {
            line += " | " + exception;
        }

        _lines.Enqueue(line);
    }
}
