using Koan.AI.Contracts;
using Koan.AI.Catalog;
using Koan.AI.Contracts.Adapters;
using Koan.Core.Hosting.App;
using Koan.Core.Nodes;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.AI.Usage;

/// <summary>
/// The concurrency gate of one source (Ai§5 T5): at most <see cref="AiProfile.MaxConcurrent"/> calls at once, a stream
/// holding its place until it ends. The layer enters it around every adapter call; an adapter keeps no semaphore.
/// </summary>
public sealed class AiProviderGate
{
    private readonly SemaphoreSlim? _permits;

    private AiProviderGate(int maxConcurrent)
    {
        Limit = Math.Max(maxConcurrent, 0);
        _permits = Limit > 0 ? new SemaphoreSlim(Limit, Limit) : null;
    }

    /// <summary>A gate that admits every call.</summary>
    public static AiProviderGate Open { get; } = new(0);

    /// <summary>How many calls the gate takes at once; 0 when it admits every call.</summary>
    public int Limit { get; }

    internal static AiProviderGate For(int maxConcurrent) => maxConcurrent > 0 ? new AiProviderGate(maxConcurrent) : Open;

    /// <summary>The gate of <paramref name="provider"/>'s source in the current host, or <see cref="Open"/> when the
    /// host composed no such source.</summary>
    public static AiProviderGate Of(IAiProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        try
        {
            return AppHost.Current?.GetService<AdapterGraph>() is { } graph && AiSourceSlot.Of(graph, provider.Id) is { } source
                ? source.Concurrency
                : Open;
        }
        catch (ObjectDisposedException)
        {
            return Open;
        }
    }

    /// <summary>Waits for a place; dispose the permit to give it back.</summary>
    public async ValueTask<Permit> Enter(CancellationToken ct)
    {
        if (_permits is null) return default;
        await _permits.WaitAsync(ct).ConfigureAwait(false);
        return new Permit(_permits);
    }

    /// <summary>A place in the gate, given back on dispose.</summary>
    public readonly struct Permit(SemaphoreSlim? permits) : IDisposable
    {
        public void Dispose() => permits?.Release();
    }
}
