using Koan.Core.Naming;

namespace Koan.Data.Abstractions.Naming;

/// <summary>
/// Storage naming for an adapter. An adapter <em>announces</em> its naming constraints via
/// <see cref="GetNamingCapability"/> (style, separators, partition rules) and <see cref="Names"/> (its name grammar); the
/// framework issues every name, so no adapter composes one itself.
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

    /// <summary>
    /// The store's name grammar: the longest name in UTF-8 bytes and the case rule for the readable part. Past the
    /// limit the framework keeps a readable prefix and appends a deterministic hash, so distinct (entity, partition)
    /// pairs stay distinct. PostgreSQL = 63, SQL Server = 128. A source binding declares its node with it as
    /// <c>AdapterProfile.Names</c>; unbounded and cased as given unless the store says otherwise.
    /// </summary>
    NameGrammar Names => NameGrammar.Unbounded;
}
