using System.Collections.Concurrent;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Connector.InMemory.Runtime;

/// <summary>Finite host-owned storage for detached Entity snapshots.</summary>
internal sealed class InMemoryState
{
    private readonly ConcurrentDictionary<StoreKey, ConcurrentDictionary<string, Record>> _stores = new();
    private readonly object _creationGate = new();

    internal ConcurrentDictionary<string, Record> Store(string source, Type root, ContainerName container)
    {
        var key = new StoreKey(source, root, container);
        if (_stores.TryGetValue(key, out var current))
            return current;

        lock (_creationGate)
        {
            if (_stores.TryGetValue(key, out current)) return current;
            if (_stores.Count >= Infrastructure.Constants.Provider.MaximumStoresPerHost)
                throw new InvalidOperationException(
                    $"InMemory reached the host bound of {Infrastructure.Constants.Provider.MaximumStoresPerHost} " +
                    "source/root/container stores.");
            var created = new ConcurrentDictionary<string, Record>(StringComparer.Ordinal);
            if (!_stores.TryAdd(key, created))
                throw new InvalidOperationException("InMemory could not publish a newly reserved host store.");
            return created;
        }
    }

    private readonly ConcurrentDictionary<string, string> _markers = new(StringComparer.Ordinal);

    /// <summary>
    /// The store marker of a source (DATA-0148), keyed exactly as <see cref="Store"/> keys its stores. It lives as
    /// long as the host's stores do and is created only when <paramref name="create"/> is set.
    /// </summary>
    internal string? Marker(string source, bool create) =>
        create
            ? _markers.GetOrAdd(source, static _ => Koan.Data.Abstractions.StoreMarker.NewId())
            : _markers.TryGetValue(source, out var marker) ? marker : null;

    // Dictionary CAS compares the observed snapshot by reference, including otherwise identical replacements.
    internal sealed class Record(string json, IReadOnlyDictionary<string, object?>? managed, DateTimeOffset? expiresAt)
    {
        public string EntityJson { get; } = json;
        public IReadOnlyDictionary<string, object?>? Managed { get; } = managed;
        public DateTimeOffset? ExpiresAt { get; } = expiresAt;
    }

    private readonly record struct StoreKey(string Source, Type Root, ContainerName Container);
}
