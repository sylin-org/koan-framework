using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Koan.Core.Observability;

namespace Koan.AI;

internal static class AiTraceScope
{
    private static readonly AsyncLocal<TraceCollector?> CurrentCollector = new();
    private static readonly AsyncLocal<ChannelWriter<AiTraceEvent>?> CurrentListener = new();

    internal static bool IsActive => CurrentCollector.Value is not null || CurrentListener.Value is not null;

    internal static void RecordStepStarted(AiStepReceipt step)
    {
        CurrentListener.Value?.TryWrite(new AiTraceEvent(
            Type: "step.started",
            Step: step,
            TimestampUtc: DateTimeOffset.UtcNow));
    }

    internal static void Record(AiStepReceipt step)
    {
        CurrentCollector.Value?.Add(step);
        CurrentListener.Value?.TryWrite(new AiTraceEvent(
            Type: "step.completed",
            Step: step,
            TimestampUtc: DateTimeOffset.UtcNow));
    }

    internal static async Task<AiTraced<T>> RunAsync<T>(Func<Task<T>> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        var parent = CurrentCollector.Value;
        var collector = new TraceCollector();
        CurrentCollector.Value = collector;
        using var bridgeScope = AmbientStepBridge.BeginAiTraceScope(AiStepTraceSink.Instance);
        var sw = Stopwatch.StartNew();

        try
        {
            var value = await operation().ConfigureAwait(false);
            sw.Stop();

            var steps = collector.Snapshot();
            if (parent is not null)
            {
                foreach (var step in steps)
                {
                    parent.Add(step);
                }
            }

            var receipt = BuildReceipt(steps, sw.Elapsed);
            return new AiTraced<T>(value, receipt);
        }
        finally
        {
            CurrentCollector.Value = parent;
        }
    }

    internal static async IAsyncEnumerable<AiTraceEvent> StreamAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        var parentCollector = CurrentCollector.Value;
        var channel = Channel.CreateUnbounded<AiTraceEvent>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        var collector = new TraceCollector();
        var sw = Stopwatch.StartNew();
        var operationTask = ExecuteStreamedOperationAsync(
            operation,
            parentCollector,
            collector,
            channel.Writer,
            sw,
            ct);

        await foreach (var evt in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            yield return evt;
        }

        await operationTask.ConfigureAwait(false);
    }

    private static async Task ExecuteStreamedOperationAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        TraceCollector? parentCollector,
        TraceCollector collector,
        ChannelWriter<AiTraceEvent> writer,
        Stopwatch sw,
        CancellationToken ct)
    {
        var prevCollector = CurrentCollector.Value;
        var prevListener = CurrentListener.Value;
        CurrentCollector.Value = collector;
        CurrentListener.Value = writer;
        using var bridgeScope = AmbientStepBridge.BeginAiTraceScope(AiStepTraceSink.Instance);

        try
        {
            var result = await operation(ct).ConfigureAwait(false);
            sw.Stop();

            var steps = collector.Snapshot();
            if (parentCollector is not null)
            {
                foreach (var step in steps)
                {
                    parentCollector.Add(step);
                }
            }

            var receipt = BuildReceipt(steps, sw.Elapsed);
            writer.TryWrite(new AiTraceEvent(
                Type: "completed",
                Result: result,
                Receipt: receipt,
                TimestampUtc: DateTimeOffset.UtcNow));
            writer.TryComplete();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            sw.Stop();
            writer.TryComplete();
        }
        catch (Exception ex)
        {
            sw.Stop();
            var steps = collector.Snapshot();
            var receipt = BuildReceipt(steps, sw.Elapsed);
            writer.TryWrite(new AiTraceEvent(
                Type: "error",
                Receipt: receipt,
                Error: ex.Message,
                TimestampUtc: DateTimeOffset.UtcNow));
            writer.TryComplete();
        }
        finally
        {
            CurrentCollector.Value = prevCollector;
            CurrentListener.Value = prevListener;
        }
    }

    private static AiReceipt BuildReceipt(IReadOnlyList<AiStepReceipt> steps, TimeSpan elapsed)
    {
        var providers = steps
            .Select(static s => s.Provider)
            .Where(static p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var models = steps
            .Select(static s => s.Model)
            .Where(static m => !string.IsNullOrWhiteSpace(m))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var tokensIn = steps.Sum(static s => s.TokensIn ?? 0);
        var tokensOut = steps.Sum(static s => s.TokensOut ?? 0);

        return new AiReceipt(
            Provider: providers.Length switch { 0 => null, 1 => providers[0], _ => string.Join(", ", providers) },
            Model: models.Length switch { 0 => null, 1 => models[0], _ => string.Join(", ", models) },
            TokensIn: tokensIn,
            TokensOut: tokensOut,
            Latency: elapsed,
            Steps: steps);
    }

    private sealed class TraceCollector
    {
        private readonly object _gate = new();
        private readonly List<AiStepReceipt> _steps = [];

        public void Add(AiStepReceipt step)
        {
            lock (_gate)
            {
                _steps.Add(step);
            }
        }

        public IReadOnlyList<AiStepReceipt> Snapshot()
        {
            lock (_gate)
            {
                return _steps.ToArray();
            }
        }
    }

    private sealed class AiStepTraceSink : IAiStepTraceSink
    {
        public static readonly AiStepTraceSink Instance = new();

        public void OnStepStarted(string name, string kind)
            => RecordStepStarted(new AiStepReceipt(name, kind, null, null, null, null, TimeSpan.Zero));

        public void OnStepCompleted(string name, string kind, TimeSpan elapsed, string? note = null)
            => Record(new AiStepReceipt(name, kind, null, null, null, null, elapsed, note));
    }
}
