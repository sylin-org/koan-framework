namespace Koan.Data.AI;

/// <summary>
/// Tracks async-local suppression depth for <c>[MediaAnalysis]</c> lifecycle hooks so background
/// write-backs of analysis outputs do not re-trigger or re-queue media analysis.
/// </summary>
internal static class MediaAnalysisReentrancyGuard
{
    private static readonly AsyncLocal<int> Depth = new();

    public static bool IsSuppressed => Depth.Value > 0;

    public static IDisposable Suppress()
    {
        Depth.Value++;
        return new Scope();
    }

    private sealed class Scope : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Depth.Value = Math.Max(0, Depth.Value - 1);
        }
    }
}
