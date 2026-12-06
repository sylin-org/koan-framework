using Koan.Core;
using Koan.Core.Hosting.Registry;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Transactions;
using Koan.Data.Core.Model;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Core.Composition;

/// <summary>
/// Makes every discovered entity's table exist before the host reports started, when the default route offers holds (ARCH-0142).
/// On such a store every writer waits for one lock, so a table made at first use can stall a hold or be made inside one, and
/// the schema changes it makes under a running application are what a new connection's first use of an FTS5 table cannot
/// survive. An entity that names its own source or adapter stays at its first use, so a store nothing elected is not touched,
/// and so does one routed by a Database axis, which has no finite list of tables, and a partition's table. A store that refuses
/// here answers at first use as it would have, so a boot does not depend on it.
/// </summary>
internal static class TablesAtBoot
{
    public static async Task<bool> Make(IServiceProvider services, ILogger? logger, CancellationToken ct)
    {
        if (ResolveHoldingDefault(services) is not { } plan) return true;
        var scopePlan = services.GetService<DataScopePlan>();
        var catalog = services.GetService<EntityCatalog>();
        // In one order, so that two entities declaring one index name settle the same way on every run.
        var roots = Roots()
            .Distinct()
            .OrderBy(static root => root.FullName, StringComparer.Ordinal)
            .Where(root =>
                catalog?.Refused.ContainsKey(root) != true &&
                DataApplicationManifest.ScopeOf(root, scopePlan) == DataEntityRouteScope.Default &&
                scopePlan?.For(root).ContainerDimensions.IsEmpty != false)
            .ToArray();
        if (roots.Length == 0) return true;

        var sourceNode = services.GetRequiredService<Readiness.DataSourceNodes>().Source(plan);
        try
        {
            await sourceNode.Ready(ct).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            logger?.LogWarning("Default store did not answer at boot; entities will initialize on first use: {Reason}",
                Redactor.DeIdentify(failure.GetBaseException().Message));
            return false;
        }

        var refused = new List<string>();
        foreach (var root in roots)
        {
            if (await Ready(root, services, ct).ConfigureAwait(false) is not { } failure) continue;
            refused.Add($"{root.Name}: {Redactor.DeIdentify(failure.GetBaseException().Message)}");
            if (!sourceNode.Status.Serves)
            {
                logger?.LogWarning("Default store stopped answering during boot; remaining entities will initialize on first use: {Entities}",
                    string.Join(Environment.NewLine, refused));
                return false;
            }
        }

        if (refused.Count > 0)
            logger?.LogWarning("These entities have no table yet, and answer at their first use: {Entities}", string.Join(Environment.NewLine, refused));
        return true;
    }

    /// <summary>Every concrete entity's root. One declared wrongly says so at its first use, as it does without this.</summary>
    private static IEnumerable<Type> Roots()
    {
        foreach (var type in KoanRegistry.GetDiscoveredImplementors(typeof(IEntity)))
        {
            if (!type.IsClass || type.IsAbstract || type.ContainsGenericParameters) continue;
            EntityDescriptor descriptor;
            try
            {
                descriptor = EntityDescriptor.For(type);
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            yield return descriptor.RootType;
        }
    }

    /// <summary>Asked of the provider, so a store that holds nothing has no repository made for it. One that cannot be resolved says so at first use.</summary>
    private static DataSourcePlan? ResolveHoldingDefault(IServiceProvider services)
    {
        try
        {
            return AdapterResolver.ResolveDefault(services).Binding is { } binding &&
                   services.GetRequiredService<DataProviderCatalog>().Find(binding.Plan.Adapter) is IHeldTransactionProvider
                ? binding.Plan
                : null;
        }
        catch (Exception failure) when (failure is AdapterResolutionException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Through the Entity's generated operations, which know its key type statically, never through a closed generic method
    /// built at run time: NativeAOT has no code for one whose key is a value type (an <c>Entity&lt;long&gt;</c>).
    /// </summary>
    private static async Task<Exception?> Ready(Type root, IServiceProvider services, CancellationToken ct)
    {
        try
        {
            await EntityOperations.For(root).EnsureRepositoryReadyUntyped(services, ct).ConfigureAwait(false);
            return null;
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            return failure;
        }
    }
}
