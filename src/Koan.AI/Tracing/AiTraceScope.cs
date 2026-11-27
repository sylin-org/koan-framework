using System.Diagnostics;

namespace Koan.AI;

internal static class AiTraceScope
{
    private static readonly AsyncLocal<TraceCollector?> CurrentCollector = new();

    internal static bool IsActive => CurrentCollector.Value is not null;

    internal static void Record(AiStepReceipt step)
    {
        CurrentCollector.Value?.Add(step);
    }

    internal static async Task<AiTraced<T>> RunAsync<T>(Func<Task<T>> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        var parent = CurrentCollector.Value;
        var collector = new TraceCollector();
        CurrentCollector.Value = collector;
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
}
