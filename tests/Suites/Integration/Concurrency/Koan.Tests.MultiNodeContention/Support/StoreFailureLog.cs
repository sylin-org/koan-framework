using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Koan.Tests.MultiNodeContention.Support;

/// <summary>
/// Collects every logged warning or error that carries a SQLite failure, from any replica it is registered on. Work
/// that runs in the background (the outbox sweeper's first sweep provisions its table) logs and retries rather than
/// throwing to a caller, so a DDL race there is only visible in the log.
/// </summary>
internal sealed class StoreFailureLog : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _failures = new();

    public IReadOnlyCollection<string> Failures => _failures.ToArray();

    public ILogger CreateLogger(string categoryName) => new Sink(this, categoryName);

    public void Dispose()
    {
    }

    private static bool IsStoreFailure(Exception? failure)
    {
        for (var current = failure; current is not null; current = current.InnerException)
        {
            if (current is SqliteException) return true;
            if (current is AggregateException aggregate && aggregate.InnerExceptions.Any(IsStoreFailure)) return true;
        }

        return false;
    }

    private sealed class Sink(StoreFailureLog owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel) || !IsStoreFailure(exception)) return;
            owner._failures.Enqueue($"[{logLevel}] {category}: {formatter(state, exception)}{Environment.NewLine}{exception}");
        }
    }
}
