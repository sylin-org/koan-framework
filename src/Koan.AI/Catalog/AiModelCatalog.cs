using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.Core.Concurrency;
using Koan.Core.Failures;

namespace Koan.AI.Catalog;

/// <summary>
/// The catalog of one AI source (Ai§4, T3): listed once and served from a snapshot until it expires, on core's
/// <see cref="BoundedMemo{TKey, TValue}"/>, so concurrent readers share one list call. A request that names a model
/// absent from the snapshot asks for one <see cref="Refresh"/>, which is single-flight too. A provider without a
/// model route is catalogued from its profile's default models, not authoritatively. Each source's handle lives on its
/// node (<see cref="AiSourceSlot.Catalog"/>), and the compose step reads it at validate.
/// </summary>
public sealed class AiModelCatalog
{
    /// <summary>How long a listed snapshot is served before the next read lists again.</summary>
    public static TimeSpan Expiry { get; } = TimeSpan.FromMinutes(15);

    private readonly IAiProvider _provider;
    private readonly BoundedMemo<long, AiModelSnapshot> _reads;
    private long _generation;
    private AiModelSnapshot? _last;

    internal AiModelCatalog(IAiProvider provider, TimeProvider? time = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _reads = new BoundedMemo<long, AiModelSnapshot>(capacity: 1, expireAfter: Expiry, time: time);
    }

    /// <summary>
    /// The model a call runs (Ai§3 Model): the one the request names, else the source's default model for
    /// <paramref name="verb"/>, else none, which a source with a default of its own (a signed-in CLI) answers with it.
    /// </summary>
    /// <param name="provider">The source the call goes to.</param>
    /// <param name="verb">The verb the call serves.</param>
    /// <param name="requested">The model the request names, or null.</param>
    public static string? Resolve(IAiProvider provider, AiVerb verb, string? requested)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (!string.IsNullOrWhiteSpace(requested)) return requested.Trim();
        return provider.Ai.DefaultModels.TryGetValue(verb, out var model) && !string.IsNullOrWhiteSpace(model)
            ? model.Trim()
            : null;
    }

    /// <summary>The last snapshot read, or null before the first read. No I/O.</summary>
    public AiModelSnapshot? Last => Volatile.Read(ref _last);

    /// <summary>The current snapshot, listing the models when none is held or the held one expired.</summary>
    public async ValueTask<AiModelSnapshot> Read(CancellationToken ct = default)
    {
        var generation = Interlocked.Read(ref _generation);
        var snapshot = await _reads.Get(generation, (key, token) => List(key, token), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var last = Last;
        while (last is null || last.Generation <= snapshot.Generation)
        {
            var previous = Interlocked.CompareExchange(ref _last, snapshot, last);
            if (ReferenceEquals(previous, last)) return snapshot;
            last = previous;
        }

        return last;
    }

    /// <summary>
    /// Lists again because <paramref name="seen"/> lacked a model a request named. Callers that saw the same snapshot
    /// share one list call; a caller that saw an older one reads the newer snapshot without listing.
    /// </summary>
    public ValueTask<AiModelSnapshot> Refresh(AiModelSnapshot seen, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(seen);
        Interlocked.CompareExchange(ref _generation, seen.Generation + 1, seen.Generation);
        return Read(ct);
    }

    /// <summary>Checks a named model against a complete listing, refreshing once before refusing a miss.</summary>
    internal async ValueTask Require(string? model, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_provider is not IAiModelCatalog || string.IsNullOrWhiteSpace(model)) return;

        var snapshot = await Read(ct).ConfigureAwait(false);
        if (snapshot.Find(model) is not null) return;

        snapshot = await Refresh(snapshot, ct).ConfigureAwait(false);
        if (snapshot.Find(model) is not null) return;

        throw new AdapterFailureException(AdapterFailureKind.InvalidRequest, nativeCode: null, retrySafe: false,
            $"AI source '{_provider.Id}' does not list model '{model.Trim()}'. Choose a model from this source's catalog or select a source that serves it.",
            nodeId: AiSourceSlot.NodeId(_provider.Id));
    }

    private async ValueTask<AiModelSnapshot> List(long generation, CancellationToken ct)
    {
        if (_provider is IAiModelCatalog listing)
        {
            var models = await listing.ListModels(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return new AiModelSnapshot { Models = models, Authoritative = true, Generation = generation };
        }

        return new AiModelSnapshot { Models = Defaults(_provider), Authoritative = false, Generation = generation };
    }

    private static AiModelDescriptor[] Defaults(IAiProvider provider)
        => provider.Ai.DefaultModels.Values
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Select(static name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => new AiModelDescriptor { Name = name, AdapterId = provider.Id, AdapterType = provider.Type })
            .ToArray();
}
