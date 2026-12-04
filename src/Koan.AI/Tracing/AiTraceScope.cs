using Koan.Core.Failures;
using Koan.AI.Usage;
using Koan.AI.Streaming;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Adapters;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Koan.Core.Observability;
using Koan.AI.Catalog;
using Koan.Core.Hosting.App;
using Koan.Core.Nodes;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.AI;

internal static class AiTraceScope
{
    private static readonly AsyncLocal<TraceCollector?> CurrentCollector = new();
    private static readonly AsyncLocal<ChannelWriter<AiTraceEvent>?> CurrentListener = new();
    private static readonly AsyncLocal<string?> CurrentStep = new();

    /// <summary>
    /// Names the adapter calls made inside the returned scope (<c>Understand&lt;T&gt;</c>, <c>Judge</c>): the facade
    /// knows what a call is for, the layer records it. Without a name a receipt is named by its verb.
    /// </summary>
    internal static StepName Named(string name)
    {
        var previous = CurrentStep.Value;
        CurrentStep.Value = name;
        return new StepName(previous);
    }

    internal readonly struct StepName(string? previous) : IDisposable
    {
        public void Dispose() => CurrentStep.Value = previous;
    }

    /// <summary>
    /// One adapter call (Ai§5 T4, T5): goes through the source's node (a node that does not serve refuses with its
    /// reason), waits for a place in the source's gate, then records one receipt with the provider, the model, the
    /// usage <paramref name="read"/> finds on the answer and the latency; a failed call's receipt carries its failure
    /// kind, and the failure is rethrown.
    /// </summary>
    internal static async Task<T> Call<T>(
        IAiProvider provider,
        string kind,
        string? model,
        Func<CancellationToken, Task<T>> call,
        Func<T, (string? Model, int? TokensIn, int? TokensOut)> read,
        CancellationToken ct,
        bool validateModel = true,
        Func<string?>? prepare = null)
    {
        var name = CurrentStep.Value ?? kind;
        var gate = await Through(provider, name, kind, model, validateModel, ct).ConfigureAwait(false);
        var samplingNote = prepare?.Invoke();
        using var permit = await gate.Enter(ct).ConfigureAwait(false);
        RecordStepStarted(new AiStepReceipt(name, kind, provider.Id, model, null, null, TimeSpan.Zero));
        var started = Stopwatch.GetTimestamp();
        T answer;
        try
        {
            answer = await call(ct).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Record(Failed(provider, name, kind, model, Stopwatch.GetElapsedTime(started), error) with { Note = samplingNote });
            throw;
        }

        var (answered, tokensIn, tokensOut) = read(answer);
        Record(Completed(provider, name, kind, answered ?? model, tokensIn, tokensOut, Stopwatch.GetElapsedTime(started)) with { Note = samplingNote });
        return answer;
    }

    /// <summary>
    /// One streaming adapter call (Ai§5 T4, T5): the gate's place is held until the stream ends or its reader stops,
    /// and the receipt carries the last chunk's model and usage.
    /// </summary>
    internal static async IAsyncEnumerable<T> CallStream<T>(
        IAiProvider provider,
        string kind,
        string? model,
        Func<CancellationToken, IAsyncEnumerable<T>> open,
        Func<T, (string? Model, int? TokensIn, int? TokensOut)>? read,
        [EnumeratorCancellation] CancellationToken ct,
        bool validateModel = true,
        Func<string?>? prepare = null)
    {
        var name = CurrentStep.Value ?? kind;
        var gate = await Through(provider, name, kind, model, validateModel, ct).ConfigureAwait(false);
        var samplingNote = prepare?.Invoke();
        using var permit = await gate.Enter(ct).ConfigureAwait(false);
        RecordStepStarted(new AiStepReceipt(name, kind, provider.Id, model, null, null, TimeSpan.Zero));
        var started = Stopwatch.GetTimestamp();
        string? answered = null;
        int? tokensIn = null, tokensOut = null;
        Exception? failure = null;
        IAsyncEnumerator<T>? chunks = null;
        try
        {
            while (true)
            {
                T chunk;
                try
                {
                    chunks ??= open(ct).GetAsyncEnumerator(ct);
                    if (!await chunks.MoveNextAsync().ConfigureAwait(false)) break;
                    chunk = chunks.Current;
                }
                catch (Exception error)
                {
                    failure = error;
                    throw;
                }

                if (read is not null)
                {
                    var usage = read(chunk);
                    answered = usage.Model ?? answered;
                    tokensIn = usage.TokensIn ?? tokensIn;
                    tokensOut = usage.TokensOut ?? tokensOut;
                }
                yield return chunk;
            }
        }
        finally
        {
            try
            {
                if (chunks is not null) await chunks.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failure = error;
                throw;
            }
            finally
            {
                var elapsed = Stopwatch.GetElapsedTime(started);
                Record(failure is null
                    ? Completed(provider, name, kind, answered ?? model, tokensIn, tokensOut, elapsed) with { Note = samplingNote }
                    : Failed(provider, name, kind, answered ?? model, elapsed, failure) with { Note = samplingNote });
            }
        }
    }

    internal static async Task EnsureReady(
        IAiProvider provider,
        string kind,
        string? model,
        bool validateModel,
        CancellationToken ct)
        => _ = await Through(provider, CurrentStep.Value ?? kind, kind, model, validateModel, ct).ConfigureAwait(false);

    /// <summary>
    /// The one place a call meets its source's node: a provider whose source the host composed waits until the node
    /// serves, then until the server it goes to (<see cref="AiSourceSlot.Serving"/>, asked once the node has run) serves,
    /// or fails with that node's reason and correction (recorded as a failed receipt), and is gated by the slot's
    /// concurrency gate. A provider with no source in the current host (no host) is not gated.
    /// </summary>
    private static async ValueTask<AiProviderGate> Through(
        IAiProvider provider, string name, string kind, string? model, bool validateModel, CancellationToken ct)
    {
        if (SlotOf(provider) is not { } slot) return AiProviderGate.Open;
        try
        {
            await slot.Node.Ready(ct).ConfigureAwait(false);
            var serving = slot.Serving();
            if (!ReferenceEquals(serving, slot.Node)) await serving.Ready(ct).ConfigureAwait(false);
            if (validateModel) await slot.Catalog.Require(model, ct).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            Record(Failed(provider, name, kind, model, TimeSpan.Zero, error));
            throw;
        }

        return slot.Concurrency;
    }

    private static AiSourceSlot? SlotOf(IAiProvider provider)
    {
        try
        {
            return AppHost.Current?.GetService<AdapterGraph>() is { } graph ? AiSourceSlot.Of(graph, provider.Id) : null;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    private static AiStepReceipt Completed(
        IAiProvider provider, string name, string kind, string? model, int? tokensIn, int? tokensOut, TimeSpan latency)
        => provider.Ai.Usage == UsageShape.None
            ? new AiStepReceipt(name, kind, provider.Id, model, null, null, latency, UsageReported: false)
            : new AiStepReceipt(name, kind, provider.Id, model, tokensIn, tokensOut, latency);

    private static AiStepReceipt Failed(
        IAiProvider provider, string name, string kind, string? model, TimeSpan latency, Exception error)
        => new(name, kind, provider.Id, model, null, null, latency,
            Failure: error switch
            {
                AdapterFailureException failure => (failure.Meaning.FamilyKind ?? failure.Meaning.Kind).ToString(),
                OperationCanceledException => "Cancelled",
                _ => nameof(AdapterFailureKind.Unknown)
            },
            UsageReported: provider.Ai.Usage != UsageShape.None);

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

    internal static async Task<AiTraced<T>> Run<T>(Func<Task<T>> operation)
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

    internal static async IAsyncEnumerable<AiTraceEvent> Stream<T>(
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
        var operationTask = ExecuteStreamedOperation(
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

    private static async Task ExecuteStreamedOperation<T>(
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
