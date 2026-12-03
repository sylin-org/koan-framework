using Koan.Core.Concurrency;
using Koan.Core.Naming;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Core.Naming;

/// <summary>
/// The storage variants of one Entity on one store and source (data 3), for both planes: a record source binding holds
/// one with no source particle; each vector repository holds one with its routed source. A variant's
/// <see cref="ContainerName"/> is issued once, on first use, under the store's capability and grammar; every later
/// operation on the same variant reads it. Holds at most <c>capacity</c> variants besides its default, least recently
/// used first. Nothing it holds is disposable.
/// </summary>
internal sealed class StorageVariants
{
    private readonly INamingProvider _store;
    private readonly IServiceProvider _services;
    private readonly BoundedMemo<VariantKey, StorageVariant> _variants;
    private StorageNamingCapability? _naming;
    private StorageVariant? _default;

    internal StorageVariants(
        Type entity,
        INamingProvider store,
        NameGrammar names,
        string? source,
        int capacity,
        IServiceProvider services)
    {
        Entity = entity ?? throw new ArgumentNullException(nameof(entity));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        Names = names ?? throw new ArgumentNullException(nameof(names));
        Source = StorageNameGenerator.NormalizeSource(source);
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _variants = new BoundedMemo<VariantKey, StorageVariant>(capacity);
    }

    public Type Entity { get; }

    public string Provider => _store.Provider;

    /// <summary>The routed source folded into every name, or null (the record plane, or the default source).</summary>
    public string? Source { get; }

    /// <summary>The store's name grammar every variant is issued under.</summary>
    public NameGrammar Names { get; }

    /// <summary>Whether these variants answer the store <paramref name="provider"/>'s name for <paramref name="entityType"/> on <paramref name="source"/>.</summary>
    public bool Serves(Type entityType, string provider, string? source)
        => Entity == entityType &&
           string.Equals(Provider, provider, StringComparison.OrdinalIgnoreCase) &&
           string.Equals(Source, StorageNameGenerator.NormalizeSource(source), StringComparison.Ordinal);

    /// <summary>The variant for <paramref name="partition"/> under the ambient container-name particles.</summary>
    public StorageVariant Variant(string? partition)
    {
        var extras = StorageNameParticleRegistry.Gather(Entity, _services);
        var trimmed = string.IsNullOrWhiteSpace(partition) ? null : partition.Trim();
        if (trimmed is null && extras.Length == 0)
        {
            var current = Volatile.Read(ref _default);
            if (current is not null) return current;
            var issued = Issue(null, "", extras);
            return Interlocked.CompareExchange(ref _default, issued, null) ?? issued;
        }

        var axis = StorageNameGenerator.AxisKey(extras);
        return _variants.Get(new VariantKey(trimmed, axis), key => Issue(key.Partition, key.Axis, extras));
    }

    private StorageVariant Issue(string? partition, string axis, Particle[] extras)
    {
        var naming = Volatile.Read(ref _naming);
        if (naming is null)
        {
            naming = _store.GetNamingCapability(_services);
            Volatile.Write(ref _naming, naming);
        }

        return new StorageVariant(partition, axis, StorageNameGenerator.Compose(Entity, partition, Source, extras, naming, Names));
    }

    private readonly record struct VariantKey(string? Partition, string Axis);
}

/// <summary>
/// One physical place an Entity's records live: a partition and a container-name axis signature, and the
/// <see cref="ContainerName"/> issued for them once.
/// </summary>
internal sealed record StorageVariant(string? Partition, string Axis, ContainerName Container);

/// <summary>
/// The D3b bridge: the storage variants of the operation in flight, so a store's existing naming call
/// (<c>factory.ResolveStorage(type, partition, services)</c>, <c>VectorAdapterNaming.GetOrCompute</c>) answers from them
/// without resolving the route again. Set and restored only by the two Data-owned facades at an operation's entry (the
/// record pipeline's guard, the vector plane's <c>ScopedVectorRepository</c>); read only by those two naming calls. D4
/// absorbs it into the operation context; D5 hands stores their binding in <c>Create</c> and deletes it.
/// </summary>
internal static class CurrentStorageVariants
{
    private static readonly AsyncLocal<StorageVariants?> Current = new();

    internal static StorageVariants? Value => Current.Value;

    /// <summary>Makes <paramref name="variants"/> current until the returned scope is disposed; null changes nothing.</summary>
    internal static Scope Enter(StorageVariants? variants)
    {
        if (variants is null) return default;
        var outer = Current.Value;
        Current.Value = variants;
        return new Scope(outer, entered: true);
    }

    internal readonly struct Scope(StorageVariants? outer, bool entered) : IDisposable
    {
        public void Dispose()
        {
            if (entered) Current.Value = outer;
        }
    }
}
