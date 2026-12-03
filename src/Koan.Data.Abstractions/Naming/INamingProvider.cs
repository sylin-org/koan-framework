namespace Koan.Data.Abstractions.Naming;

/// <summary>
/// Storage naming for an adapter. An adapter <em>announces</em> its naming constraints via
/// <see cref="GetNamingCapability"/> (style, separators, partition rules, name grammar); the framework issues every
/// name, so no adapter composes one itself.
/// </summary>
public interface INamingProvider
{
    /// <summary>Provider key (e.g., "sqlite", "mongo", "weaviate").</summary>
    string Provider { get; }

    /// <summary>
    /// Announce this adapter's naming constraints. Called by the framework on a memo miss; may read the
    /// adapter's options from <paramref name="services"/>.
    /// </summary>
    StorageNamingCapability GetNamingCapability(System.IServiceProvider services);
}
