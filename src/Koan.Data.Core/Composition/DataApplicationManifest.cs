using Koan.Data.Abstractions.Naming;
using System.Reflection;
using Koan.Core.Hosting.Registry;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Sorting;
using Koan.Data.Core.Model;
using Koan.Data.Core.Stores;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Core.Composition;

/// <summary>One immutable, exhaustive host-owned description of the application's concrete Entity roots.</summary>
internal sealed class DataApplicationManifest
{
    public DataApplicationManifest(
        IServiceProvider services,
        DataScopePlan scopePlan,
        IFieldTransformInspector transforms,
        IEnumerable<IReadFilterContributor> readContributors)
        : this(
            services,
            scopePlan,
            transforms,
            readContributors,
            KoanRegistry.GetDiscoveredImplementors(typeof(IEntity)))
    {
    }

    internal DataApplicationManifest(
        IServiceProvider services,
        DataScopePlan scopePlan,
        IFieldTransformInspector transforms,
        IEnumerable<IReadFilterContributor> readContributors,
        IEnumerable<Type> entityTypes)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(scopePlan);
        ArgumentNullException.ThrowIfNull(transforms);
        ArgumentNullException.ThrowIfNull(readContributors);
        ArgumentNullException.ThrowIfNull(entityTypes);

        var contributors = readContributors.ToArray();
        var concrete = entityTypes
            .Where(static type => type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters)
            .Distinct()
            .OrderBy(static type => type.FullName ?? type.Name, StringComparer.Ordinal)
            .ToArray();
        foreach (var type in concrete) EntityTypeCatalog.Register(type);

        Roots = concrete
            .Select(EntityDescriptor.For)
            .GroupBy(static descriptor => descriptor.RootType)
            .Select(group => Compile(
                services,
                scopePlan,
                transforms,
                contributors,
                group.Key,
                group.Select(static descriptor => descriptor.EntityType).ToArray()))
            .OrderBy(static root => root.RootIdentity, StringComparer.Ordinal)
            .ToArray();
    }

    internal IReadOnlyList<DataEntityRootPlan> Roots { get; }

    private static DataEntityRootPlan Compile(
        IServiceProvider services,
        DataScopePlan scopePlan,
        IFieldTransformInspector transforms,
        IReadOnlyList<IReadFilterContributor> contributors,
        Type root,
        IReadOnlyList<Type> familyTypes)
    {
        var descriptor = EntityDescriptor.For(root);
        var blockers = new List<DataManifestBlocker>();
        var scope = ScopeOf(root, scopePlan);
        var family = familyTypes.Append(root).Distinct().ToArray();

        if (descriptor.KeyType != typeof(string))
            blockers.Add(new(
                "koan.data.cutover.key-unsupported",
                $"Entity root '{root.FullName}' uses key '{descriptor.KeyType.FullName}'.",
                "Use a provider-stable string Entity identity for this cutover envelope."));
        if (!scopePlan.For(root).PhysicalDimensions.IsEmpty)
            blockers.Add(new(
                "koan.data.cutover.database-axis",
                $"Entity root '{root.FullName}' is routed by a Database axis.",
                "Exclude the root from default-route promotion or supply a finite axis inventory in a later envelope."));
        var managedTypes = family.Where(type => ManagedFieldRegistry.ForType(type).Count != 0).ToArray();
        if (managedTypes.Length != 0)
            blockers.Add(new(
                "koan.data.cutover.managed-fields",
                $"Entity family '{root.FullName}' has framework-managed stored fields on {Types(managedTypes)}.",
                "Graduate a managed-field migration envelope before promoting this application."));
        var scopedTypes = family.Where(type => !scopePlan.For(type).IsEmpty).ToArray();
        if (scopedTypes.Length != 0)
            blockers.Add(new(
                "koan.data.cutover.segmentation",
                $"Entity family '{root.FullName}' participates in scoped isolation on {Types(scopedTypes)}.",
                "Graduate finite scope inventory before promoting this application."));
        var overrideTypes = family.Where(type => OperationOverrideRegistry.ForDelete(type) is not null).ToArray();
        if (overrideTypes.Length != 0)
            blockers.Add(new(
                "koan.data.cutover.operation-override",
                $"Entity family '{root.FullName}' has a Data operation override on {Types(overrideTypes)}.",
                "Remove the override or graduate its exact raw-state migration contract."));
        var transformedTypes = family.Where(transforms.HasTransformsFor).ToArray();
        if (transformedTypes.Length != 0)
            blockers.Add(new(
                "koan.data.cutover.stored-transform",
                $"Entity family '{root.FullName}' has stored-field transforms on {Types(transformedTypes)}.",
                "Graduate a transform-preserving raw envelope before promoting this application."));
        var filteredTypes = family.Where(type => contributors.Any(contributor =>
            contributor.ExcludesFromCache(type))).ToArray();
        if (filteredTypes.Length != 0)
            blockers.Add(new(
                "koan.data.cutover.read-filter",
                $"Entity family '{root.FullName}' has a non-equality read filter on {Types(filteredTypes)}.",
                "Graduate the read-filter's complete physical-slice inventory before promotion."));

        IDataEntityRootAccessor? accessor = null;
        if (descriptor.KeyType == typeof(string))
        {
            var accessorType = typeof(DataEntityRootAccessor<>).MakeGenericType(root);
            accessor = (IDataEntityRootAccessor?)Activator.CreateInstance(accessorType, services)
                ?? throw new InvalidOperationException($"Could not compile the Data manifest accessor for '{root.FullName}'.");
        }

        return new DataEntityRootPlan(
            root,
            descriptor.KeyType,
            EntityTypeCatalog.TypeId(root),
            scope,
            familyTypes.OrderBy(static type => type.FullName ?? type.Name, StringComparer.Ordinal).ToArray(),
            blockers,
            accessor);
    }

    /// <summary>Whether a root lives on the default route: not under a Database axis, and naming no adapter or source of its own.</summary>
    internal static DataEntityRouteScope ScopeOf(Type root, DataScopePlan? scopePlan = null)
        => scopePlan?.For(root).PhysicalDimensions.IsEmpty == false ||
           Model.EntityDescriptor.For(root) is { Adapter: not null } or { DataSource: not null }
            ? DataEntityRouteScope.OutsideDefault
            : DataEntityRouteScope.Default;

    private static string Types(IEnumerable<Type> types)
        => string.Join(", ", types
            .Select(static type => $"'{type.FullName ?? type.Name}'")
            .Order(StringComparer.Ordinal));
}

internal enum DataEntityRouteScope
{
    Default,
    OutsideDefault
}

internal sealed record DataManifestBlocker(string Code, string Reason, string Correction);

internal sealed record DataEntityRootPlan(
    Type RootType,
    Type KeyType,
    string RootIdentity,
    DataEntityRouteScope RouteScope,
    IReadOnlyList<Type> FamilyTypes,
    IReadOnlyList<DataManifestBlocker> Blockers,
    IDataEntityRootAccessor? Accessor)
{
    internal bool IsEligible => RouteScope == DataEntityRouteScope.Default && Blockers.Count == 0 && Accessor is not null;
}

internal interface IDataEntityRootAccessor
{
    Type RootType { get; }
    string ExpectedContainer(IRecordStoreFactory factory);
    bool SupportsBoundedTraversal(IRecordStoreFactory factory, string source);
    IDataEntityRootSession Open(IRecordStoreFactory factory, string source);
    /// <summary>The root's catalog-only schema investigation on <paramref name="source"/> through
    /// <paramref name="factory"/>'s raw repository (DATA-0183), or null when that repository does not answer it.</summary>
    Task<SchemaInvestigationReport?> Investigate(IRecordStoreFactory factory, string source, CancellationToken ct);
}

internal interface IDataEntityRootSession
{
    Task EnsureReady(CancellationToken ct);
    /// <summary>The next <paramref name="pageSize"/> rows in identity order after <paramref name="after"/>, or the first ones.</summary>
    Task<DataEntityPage> ReadPage(string? after, int pageSize, CancellationToken ct);
    Task<IReadOnlyList<object?>> ReadByIds(IReadOnlyList<string> ids, CancellationToken ct);
    Task Upsert(IReadOnlyList<object> entities, CancellationToken ct);
}

internal sealed record DataEntityPage(IReadOnlyList<object> Items, bool HasMore);

internal sealed class DataEntityRootAccessor<TEntity>(IServiceProvider services) : IDataEntityRootAccessor
    where TEntity : class, IEntity<string>
{
    public Type RootType => typeof(TEntity);

    public string ExpectedContainer(IRecordStoreFactory factory)
        => factory.ResolveStorage(typeof(TEntity), null, services);

    public bool SupportsBoundedTraversal(IRecordStoreFactory factory, string source)
    {
        var path = Bind(factory, source).Path<TEntity, string>();
        var capabilities = path.Capabilities.Tokens;
        return path.Capabilities.Query &&
               capabilities.Has(DataCaps.Query.ProviderBoundedPaging) &&
               Session.Seek(capabilities) is not null;
    }

    public IDataEntityRootSession Open(IRecordStoreFactory factory, string source)
        => new Session(Bind(factory, source));

    public async Task<SchemaInvestigationReport?> Investigate(IRecordStoreFactory factory, string source, CancellationToken ct)
    {
        var binding = Bind(factory, source);
        var path = binding.Path<TEntity, string>();
        var operation = Capture(binding, ct);
        return path.Capabilities.Tokens.Has(DataCaps.Schema.Investigation) && path.Capabilities.Instructions
            ? await path.Execute<SchemaInvestigationReport>(operation, new Instruction(DataInstructions.SchemaInvestigate), ct)
                .ConfigureAwait(false)
            : null;
    }

    private SourceBinding Bind(IRecordStoreFactory factory, string source)
    {
        var stamp = AdapterResolver.ResolveExplicitStamp(services, services.GetRequiredService<DataSourceRegistry>(), factory, source);
        return services.GetRequiredService<SourceBindings>().For(EntityDescriptor.For<TEntity>(), stamp);
    }

    private static DataOperationContext Capture(SourceBinding binding, CancellationToken ct)
        => DataOperationContext.Capture(DataScopeBinding.Empty, "verified cutover", binding.Variants, null, ct);

    private sealed class Session(SourceBinding binding) : IDataEntityRootSession
    {
        private readonly IStorePath<TEntity, string> _path = binding.Path<TEntity, string>();
        private string Provider => binding.Factory.Provider;

        public Task EnsureReady(CancellationToken ct) => _path.EnsureReady(Capture(binding, ct), ct);

        private static readonly IReadOnlyList<SortSpec> IdentityOrder =
            SortBuilder<TEntity>.Build(sort => sort.OrderBy(entity => entity.Id));

        /// <summary>The identity seek this provider applies, or null when it cannot push one (NK-206).</summary>
        internal static Keyset<TEntity>? Seek(Koan.Core.Capabilities.CapabilitySet capabilities)
            => Keyset<TEntity>.IdentityFirst(IdentityOrder, static _ => true) is { } seek
               && seek.Pushes(capabilities.Detail<Koan.Data.Abstractions.Filtering.FilterSupport>(DataCaps.Query.Filter)
                              ?? Koan.Data.Abstractions.Filtering.FilterSupport.None)
                ? seek
                : null;

        // Each page continues after the last identity read rather than at a numbered offset, so a page costs the
        // same however deep into the root it is, and the root's size is not capped by an Int32 offset.
        public async Task<DataEntityPage> ReadPage(string? after, int pageSize, CancellationToken ct)
        {
            if (pageSize <= 0) throw new ArgumentOutOfRangeException(nameof(pageSize));
            var operation = Capture(binding, ct);
            var capabilities = _path.Capabilities.Tokens;
            if (!capabilities.Has(DataCaps.Query.ProviderBoundedPaging))
                throw new NotSupportedException(
                    $"Adapter '{Provider}' does not advertise provider-bounded paging for '{typeof(TEntity).FullName}'.");
            if (!_path.Capabilities.Query)
                throw new NotSupportedException(
                    $"Adapter '{Provider}' does not expose structured queries for '{typeof(TEntity).FullName}'.");

            var seek = Seek(capabilities)
                ?? throw new NotSupportedException(
                    $"Adapter '{Provider}' cannot apply an identity seek for '{typeof(TEntity).FullName}'.");
            var definition = QueryDefinition.All.WithSort(IdentityOrder);
            if (after is not null) definition = definition.Where(seek.After(new KeysetKey([after])));
            definition = definition
                .WithPagination(1, pageSize)
                .WithCountStrategy(null);
            var result = await _path.Query(operation, definition, ct).ConfigureAwait(false);
            QueryReceiptValidator.Validate(definition, result);
            if (!result.PaginationHandled || !result.SortFullyHandled(definition) || result.Items.Count > pageSize)
                throw new QueryReceiptRejectedException(
                    typeof(TEntity).FullName ?? typeof(TEntity).Name,
                    !result.PaginationHandled ? QueryReceiptAxis.Pagination : QueryReceiptAxis.Sort,
                    "Verified cutover requires provider-handled bounded pages in stable Entity-ID order.");
            return new DataEntityPage(result.Items.Cast<object>().ToArray(), result.Items.Count == pageSize);
        }

        public async Task<IReadOnlyList<object?>> ReadByIds(IReadOnlyList<string> ids, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(ids);
            if (ids.Count == 0) return [];
            var requested = ids.ToHashSet(StringComparer.Ordinal);
            if (requested.Count != ids.Count)
                throw new InvalidDataException(
                    $"Verified cutover received duplicate identities for Entity root '{typeof(TEntity).FullName}'.");

            var operation = Capture(binding, ct);
            var returned = await _path.GetMany(operation, ids, ct).ConfigureAwait(false);
            var byId = new Dictionary<string, TEntity>(StringComparer.Ordinal);
            foreach (var entity in returned)
            {
                if (entity is null) continue;
                if (!requested.Contains(entity.Id) || !byId.TryAdd(entity.Id, entity))
                    throw new InvalidDataException(
                        $"Adapter '{Provider}' returned an unexpected or duplicate identity while verifying " +
                        $"Entity root '{typeof(TEntity).FullName}'.");
            }

            var aligned = new object?[ids.Count];
            for (var index = 0; index < ids.Count; index++)
                aligned[index] = byId.GetValueOrDefault(ids[index]);
            return aligned;
        }

        public async Task Upsert(IReadOnlyList<object> entities, CancellationToken ct)
        {
            var typed = new TEntity[entities.Count];
            for (var index = 0; index < entities.Count; index++)
                typed[index] = entities[index] as TEntity
                    ?? throw new InvalidDataException(
                        $"Cutover record {index} is not assignable to Entity root '{typeof(TEntity).FullName}'.");
            var operation = Capture(binding, ct);
            var affected = await _path.UpsertMany(operation, StoreCall.None, typed, ct).ConfigureAwait(false);
            if (affected != typed.Length)
                throw new BulkMutationReceiptRejectedException(
                    typeof(TEntity).FullName ?? typeof(TEntity).Name,
                    typed.Length,
                    affected,
                    Koan.Data.Abstractions.Failures.DataCommitOutcome.Unknown);
        }
    }
}
