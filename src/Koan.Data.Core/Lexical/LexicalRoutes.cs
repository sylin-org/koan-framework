using System.Collections.Concurrent;
using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Lexical;
using Microsoft.Extensions.DependencyInjection;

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
    private static readonly ConcurrentDictionary<Type, Func<IServiceProvider, CancellationToken, Task<LexicalProbeResult>>> Probes = new();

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
    public static Task<LexicalProbeResult> Probe(Type entityType, IServiceProvider services, CancellationToken ct) =>
        Probes.GetOrAdd(entityType, static type =>
        {
            var key = KeyTypeOf(type);
            var method = typeof(LexicalRoutes)
                .GetMethod(nameof(ProbeOf), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(type, key);
            return (Func<IServiceProvider, CancellationToken, Task<LexicalProbeResult>>)Delegate.CreateDelegate(
                typeof(Func<IServiceProvider, CancellationToken, Task<LexicalProbeResult>>), method);
        })(services, ct);

    private static string ResolveProviderOf<TEntity>(IServiceProvider services, DataSourceRegistry registry)
        where TEntity : class =>
        AdapterResolver.ResolveForEntity<TEntity>(services, registry).Adapter;

    private static async Task<LexicalProbeResult> ProbeOf<TEntity, TKey>(IServiceProvider services, CancellationToken ct)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var repository = services.GetRequiredService<IDataService>().GetRepository<TEntity, TKey>();
        if (!DataCaps.Describe(repository, repository.GetType().Name).Has(DataCaps.Query.Lexical) ||
            repository is not ILexicalSearchRepository<TEntity, TKey> lexical)
        {
            return new LexicalProbeResult(KeepsNativeIndex: false, Status: null);
        }

        try
        {
            var status = await lexical.Status(ct).ConfigureAwait(false);
            return new LexicalProbeResult(KeepsNativeIndex: true, Status: status);
        }
        catch (NotSupportedException)
        {
            return new LexicalProbeResult(KeepsNativeIndex: false, Status: null);
        }
    }

    private static Type KeyTypeOf(Type entityType) =>
        entityType.GetInterfaces()
            .Single(static contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IEntity<>))
            .GetGenericArguments()[0];
}
