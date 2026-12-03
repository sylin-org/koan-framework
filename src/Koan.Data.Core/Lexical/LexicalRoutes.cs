using System.Collections.Concurrent;
using System.Reflection;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Lexical;

internal readonly record struct LexicalProbeResult(bool KeepsNativeIndex, LexicalIndexStatus? Status);

/// <summary>
/// Reaches the typed Data surface for an entity known only as a <see cref="Type"/>: the facts projector and the health
/// contributor enumerate discovered entity types, and the generic statics they need are closed once per type here.
/// Nothing on a hot path uses this.
/// </summary>
internal static class LexicalRoutes
{
    private static readonly ConcurrentDictionary<Type, Func<IServiceProvider, DataSourceRegistry, string>> Providers = new();

    /// <summary>The provider the entity's route elects under the ambient context.</summary>
    public static string ResolveProvider(Type entityType, IServiceProvider services, DataSourceRegistry registry) =>
        Providers.GetOrAdd(entityType, static type =>
        {
            var method = typeof(LexicalRoutes)
                .GetMethod(nameof(ResolveProviderOf), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(type);
            return (Func<IServiceProvider, DataSourceRegistry, string>)Delegate.CreateDelegate(
                typeof(Func<IServiceProvider, DataSourceRegistry, string>), method);
        })(services, registry);

    /// <summary>
    /// Probes whether the entity's routed repository advertises <see cref="DataCaps.Query.Lexical"/> and, if so,
    /// reads its native full-text index status.
    /// </summary>
    /// <remarks>The Entity's generated operations probe under its own key type, so no generic method is closed over the
    /// key at run time (ARCH-0150).</remarks>
    public static Task<LexicalProbeResult> Probe(Type entityType, IServiceProvider services, CancellationToken ct) =>
        EntityOperations.For(entityType).KeyErased.ProbeLexical(services, ct);

    // Closed over the Entity type alone, a reference type: the instantiation shares canonical code (ARCH-0150 allowlist).
    private static string ResolveProviderOf<TEntity>(IServiceProvider services, DataSourceRegistry registry)
        where TEntity : class =>
        AdapterResolver.ResolveForEntity<TEntity>(services, registry).Adapter;
}
