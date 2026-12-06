using System.Reflection;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Stores;

namespace Koan.Data.Abstractions.Capabilities;

/// <summary>
/// Typed capabilities bound once when a store path or repository binding is built (data §5).
/// Replaces legacy token bags and runtime <c>Describe(...)</c> scanning.
/// </summary>
public sealed record DataCapabilities
{
    private static readonly FilterSupport DefaultEmptyFilterSupport = FilterSupport.None;
    private static readonly FilterExecutionProfile DefaultFilterExecution = new(FilterExecutionKind.Native);

    public string Owner { get; init; } = "unknown";
    public bool Primitive { get; init; }
    public bool Persistent { get; init; }
    public bool SingleWriterProcess { get; init; }

    public bool Query { get; init; }
    public bool Linq { get; init; }
    public bool RawQuery { get; init; }
    public FilterSupport FilterSupport { get; init; } = DefaultEmptyFilterSupport;
    public FilterExecutionProfile FilterExecution { get; init; } = DefaultFilterExecution;
    public bool HasFilter => FilterSupport.ScalarOperators.Count > 0 || FilterSupport.CollectionOperators.Count > 0;
    public bool BoundedPaging { get; init; }
    public bool BoundedCandidates { get; init; }
    public bool FastCount { get; init; }
    public bool OptimizedCount { get; init; }
    public bool Aggregate { get; init; }
    public bool Lexical { get; init; }
    public bool Projection { get; init; }
    public bool Counterpart { get; init; }
    public bool Instructions { get; init; }

    public bool BulkRead { get; init; }
    public int? MaxReadKeys { get; init; }
    public bool BulkWrite { get; init; }
    public int? MaxWriteItems { get; init; }
    public bool ReportsWriteOutcomes { get; init; }
    public bool BulkRemove { get; init; }
    public int? MaxRemoveItems { get; init; }
    public bool ReportsRemoveOutcomes { get; init; }

    public bool AtomicBatch { get; init; }
    public bool AtomicCommit { get; init; }
    public bool HeldTransaction { get; init; }
    public bool MutationOutcomes { get; init; }
    public bool FastClear { get; init; }
    public bool ConditionalReplace { get; init; }
    public bool ConditionalDelete { get; init; }
    public bool InsertOnly { get; init; }
    public bool RevisionedWrite { get; init; }
    public bool PartialWrite { get; init; }
    public bool NativeExpiry { get; init; }
    public bool IndexStore { get; init; }
    public bool StoreGeneratedIdentity { get; init; }

    public bool RowScoped { get; init; }
    public bool ContainerScoped { get; init; }
    public bool DatabaseScoped { get; init; }

    public bool SchemaInvestigation { get; init; }
    public bool ColumnsLayout { get; init; }

    public static DataCapabilities Empty(string owner = "unknown") => new() { Owner = owner };

    public bool SupportsIsolation(DataIsolationRequirement requirement) => requirement switch
    {
        DataIsolationRequirement.None => true,
        DataIsolationRequirement.RowScoped => RowScoped,
        DataIsolationRequirement.ContainerScoped => ContainerScoped,
        DataIsolationRequirement.DatabaseScoped => DatabaseScoped,
        _ => false
    };

    /// <summary>Outward wire names for query capabilities (diagnostic / well-known endpoints only).</summary>
    public IReadOnlyList<string> QueryCapabilityIds()
    {
        var ids = new List<string>(10);
        if (RawQuery) ids.Add(DataCapabilityIds.QueryString);
        if (Linq) ids.Add(DataCapabilityIds.QueryLinq);
        if (FastCount) ids.Add(DataCapabilityIds.QueryFastCount);
        if (OptimizedCount) ids.Add(DataCapabilityIds.QueryOptimizedCount);
        if (HasFilter) ids.Add(DataCapabilityIds.QueryFilter);
        if (Query) ids.Add(DataCapabilityIds.QueryFilterExecution);
        if (BoundedPaging) ids.Add(DataCapabilityIds.QueryProviderBoundedPaging);
        if (Lexical) ids.Add(DataCapabilityIds.QueryLexical);
        if (Projection) ids.Add(DataCapabilityIds.QueryProjection);
        if (Aggregate) ids.Add(DataCapabilityIds.QueryAggregate);
        return ids;
    }

    /// <summary>Outward wire names for write capabilities (diagnostic / HTTP header endpoints only).</summary>
    public IReadOnlyList<string> WriteCapabilityIds()
    {
        var ids = new List<string>(13);
        if (BulkRead) ids.Add(DataCapabilityIds.WriteBulkRead);
        if (BulkWrite) ids.Add(DataCapabilityIds.WriteBulkUpsert);
        if (BulkRemove) ids.Add(DataCapabilityIds.WriteBulkDelete);
        if (AtomicBatch) ids.Add(DataCapabilityIds.WriteAtomicBatch);
        if (AtomicCommit) ids.Add(DataCapabilityIds.WriteAtomicCommit);
        if (HeldTransaction) ids.Add(DataCapabilityIds.WriteHeldTransaction);
        if (MutationOutcomes) ids.Add(DataCapabilityIds.WriteMutationOutcomes);
        if (FastClear) ids.Add(DataCapabilityIds.WriteFastRemove);
        if (ConditionalReplace) ids.Add(DataCapabilityIds.WriteConditionalReplace);
        if (ConditionalDelete) ids.Add(DataCapabilityIds.WriteConditionalDelete);
        if (InsertOnly) ids.Add(DataCapabilityIds.WriteInsertOnly);
        if (RevisionedWrite) ids.Add(DataCapabilityIds.WriteRevisionedWrite);
        if (PartialWrite) ids.Add(DataCapabilityIds.WritePartialWrite);
        return ids;
    }

    /// <summary>All outward diagnostic capability identifiers realized by this binding.</summary>
    public IReadOnlyList<string> AllCapabilityIds()
    {
        var ids = new List<string>(28);
        if (Persistent) ids.Add(DataCapabilityIds.Persistency);
        ids.AddRange(QueryCapabilityIds());
        ids.AddRange(WriteCapabilityIds());
        if (NativeExpiry) ids.Add(DataCapabilityIds.RetentionTtlIndex);
        if (RowScoped) ids.Add(DataCapabilityIds.IsolationRowScoped);
        if (ContainerScoped) ids.Add(DataCapabilityIds.IsolationContainerScoped);
        if (DatabaseScoped) ids.Add(DataCapabilityIds.IsolationDatabaseScoped);
        if (SchemaInvestigation) ids.Add(DataCapabilityIds.SchemaInvestigation);
        if (ColumnsLayout) ids.Add(DataCapabilityIds.SchemaColumnsLayout);
        return ids;
    }

    /// <summary>Returns the bound capabilities of <paramref name="repository"/> in O(1) when it implements <see cref="IHasDataCapabilities"/>.</summary>
    public static DataCapabilities For(object repository, string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository is IHasDataCapabilities bound)
            return string.IsNullOrWhiteSpace(owner) || string.Equals(bound.Capabilities.Owner, owner, StringComparison.Ordinal)
                ? bound.Capabilities
                : bound.Capabilities with { Owner = owner };

        var type = repository.GetType();
        var interfaces = type.GetInterfaces();
        var repoInterface = FindOpenGeneric(interfaces, typeof(IDataRepository<,>));
        if (repoInterface is not null)
        {
            var args = repoInterface.GetGenericArguments();
            return FromRepositoryType(repository, interfaces, args[0], args[1], owner ?? type.Name);
        }

        return Empty(owner ?? type.Name);
    }

    private static DataCapabilities FromRepositoryType(
        object repository,
        Type[] interfaces,
        Type entityType,
        Type keyType,
        string owner)
    {
        var traits = (repository as IDataRepositoryTraits)?.Traits;
        var queryIface = FindInterface(interfaces, typeof(IQueryRepository<,>), entityType, keyType);
        var hasQuery = queryIface is not null && ReadProperty(queryIface, repository, "SupportsQuery", false);
        var bulkReadIface = FindInterface(interfaces, typeof(IBulkRead<,>), entityType, keyType);
        var bulkWriteIface = FindInterface(interfaces, typeof(IBulkWrite<,>), entityType, keyType);
        var bulkRemoveIface = FindInterface(interfaces, typeof(IBulkRemove<>), keyType);
        var hasFastCount = FindInterface(interfaces, typeof(IFastCount<,>), entityType, keyType) is not null;
        var hasFastClear = repository is IFastClear;
        var hasNativeExpiry = FindInterface(interfaces, typeof(INativeExpiry<,>), entityType, keyType) is not null;
        var hasPartialWrite = FindInterface(interfaces, typeof(IPartialWrite<,>), entityType, keyType) is not null;
        var hasRevisioned = FindInterface(interfaces, typeof(IRevisionedWrite<,>), entityType, keyType) is not null;
        var hasAtomicBatch = FindInterface(interfaces, typeof(IAtomicBatch<,>), entityType, keyType) is not null;
        var hasIndexStore = repository is IIndexStore;
        var identity = repository as IStoreGeneratedIdentity;
        var conditionalWriteIface = FindInterface(interfaces, typeof(IConditionalWriteRepository<,>), entityType, keyType);
        var supportsConditionalReplace = conditionalWriteIface is not null
            && ReadProperty(conditionalWriteIface, repository, "SupportsConditionalReplace", false);
        var conditionalDeleteIface = FindInterface(interfaces, typeof(IConditionalDeleteRepository<,>), entityType, keyType);
        var supportsConditionalDelete = conditionalDeleteIface is not null
            && ReadProperty(conditionalDeleteIface, repository, "SupportsConditionalDelete", false);
        var insertOnlyIface = FindInterface(interfaces, typeof(IInsertOnlyRepository<,>), entityType, keyType);
        var supportsInsertOnly = insertOnlyIface is not null
            && ReadProperty(insertOnlyIface, repository, "SupportsInsertOnly", false);
        var lexicalIface = FindInterface(interfaces, typeof(ILexicalSearchRepository<,>), entityType, keyType);
        var supportsLexical = lexicalIface is not null
            && ReadProperty(lexicalIface, repository, "SupportsLexical", false);
        var mutationOutcomeIface = FindInterface(interfaces, typeof(IMutationOutcomeRepository<,>), entityType, keyType);
        var supportsMutationOutcomes = mutationOutcomeIface is not null
            && ReadProperty(mutationOutcomeIface, repository, "SupportsMutationOutcomes", false);

        return new DataCapabilities
        {
            Owner = owner,
            Primitive = false,
            Persistent = traits?.Persistent ?? false,
            Query = hasQuery,
            Linq = hasQuery,
            RawQuery = FindInterface(interfaces, typeof(IRawQueryRepository<,>), entityType, keyType) is not null,
            FilterSupport = hasQuery ? ReadProperty(queryIface!, repository, "FilterSupport", DefaultEmptyFilterSupport) : DefaultEmptyFilterSupport,
            FilterExecution = hasQuery ? ReadProperty(queryIface!, repository, "FilterExecution", DefaultFilterExecution) : DefaultFilterExecution,
            BoundedPaging = hasQuery && ReadProperty(queryIface!, repository, "SupportsBoundedPaging", false),
            BoundedCandidates = FindInterface(interfaces, typeof(IBoundedQueryRepository<,>), entityType, keyType) is not null,
            FastCount = hasFastCount || (hasQuery && ReadProperty(queryIface!, repository, "SupportsFastCount", false)),
            OptimizedCount = hasQuery && ReadProperty(queryIface!, repository, "SupportsOptimizedCount", false),
            Aggregate = FindInterface(interfaces, typeof(IAggregateRepository<,>), entityType, keyType) is not null,
            Lexical = supportsLexical,
            Projection = hasQuery && ReadProperty(queryIface!, repository, "SupportsProjection", false),
            Counterpart = repository is ICounterpartQueryRepository,
            Instructions = FindInterface(interfaces, typeof(IInstructionExecutor<>), entityType) is not null,
            BulkRead = bulkReadIface is not null || (traits?.BulkRead ?? false),
            MaxReadKeys = bulkReadIface is not null ? ReadProperty<int?>(bulkReadIface, repository, "MaxKeys", null) : null,
            BulkWrite = bulkWriteIface is not null || (traits?.BulkWrite ?? false),
            MaxWriteItems = bulkWriteIface is not null ? ReadProperty<int?>(bulkWriteIface, repository, "MaxItems", null) : null,
            ReportsWriteOutcomes = bulkWriteIface is not null && ReadProperty(bulkWriteIface, repository, "ReportsItemOutcomes", false),
            BulkRemove = bulkRemoveIface is not null || (traits?.BulkRemove ?? false),
            MaxRemoveItems = bulkRemoveIface is not null ? ReadProperty<int?>(bulkRemoveIface, repository, "MaxItems", null) : null,
            ReportsRemoveOutcomes = bulkRemoveIface is not null && ReadProperty(bulkRemoveIface, repository, "ReportsItemOutcomes", false),
            AtomicBatch = hasAtomicBatch || (traits?.AtomicBatch ?? false),
            AtomicCommit = traits?.AtomicCommit ?? false,
            HeldTransaction = traits?.HeldTransaction ?? false,
            MutationOutcomes = supportsMutationOutcomes,
            FastClear = hasFastClear || (traits?.FastClear ?? false),
            ConditionalReplace = supportsConditionalReplace || hasRevisioned,
            ConditionalDelete = supportsConditionalDelete || hasRevisioned,
            InsertOnly = supportsInsertOnly,
            RevisionedWrite = hasRevisioned,
            PartialWrite = hasPartialWrite,
            NativeExpiry = hasNativeExpiry || (traits?.NativeExpiry ?? false),
            IndexStore = hasIndexStore,
            StoreGeneratedIdentity = identity is not null && identity.CanGenerate(keyType),
            RowScoped = (traits?.RowScoped ?? false) || (supportsConditionalReplace && supportsInsertOnly),
            ContainerScoped = traits?.ContainerScoped ?? false,
            DatabaseScoped = traits?.DatabaseScoped ?? false,
            SchemaInvestigation = traits?.SchemaInvestigation ?? false,
            ColumnsLayout = traits?.ColumnsLayout ?? false
        };
    }

    private static Type? FindOpenGeneric(Type[] interfaces, Type openGeneric)
    {
        foreach (var iface in interfaces)
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == openGeneric)
                return iface;
        return null;
    }

    private static Type? FindInterface(Type[] interfaces, Type openGeneric, Type arg0)
    {
        foreach (var iface in interfaces)
        {
            if (!iface.IsGenericType || iface.GetGenericTypeDefinition() != openGeneric) continue;
            var args = iface.GetGenericArguments();
            if (args.Length == 1 && args[0] == arg0) return iface;
        }
        return null;
    }

    private static Type? FindInterface(Type[] interfaces, Type openGeneric, Type arg0, Type arg1)
    {
        foreach (var iface in interfaces)
        {
            if (!iface.IsGenericType || iface.GetGenericTypeDefinition() != openGeneric) continue;
            var args = iface.GetGenericArguments();
            if (args.Length == 2 && args[0] == arg0 && args[1] == arg1) return iface;
        }
        return null;
    }

    private static TValue ReadProperty<TValue>(Type iface, object instance, string propertyName, TValue fallback)
    {
        var prop = iface.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        if (prop?.GetMethod is not { } getter) return fallback;
        var value = getter.Invoke(instance, null);
        return value is TValue typed ? typed : fallback;
    }

    /// <summary>Builds <see cref="DataCapabilities"/> directly from the typed interfaces and traits of a repository.</summary>
    public static DataCapabilities FromRepository<TEntity, TKey>(
        IDataRepository<TEntity, TKey> repository,
        string? owner = null)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository is IHasDataCapabilities bound)
            return string.IsNullOrWhiteSpace(owner) || string.Equals(bound.Capabilities.Owner, owner, StringComparison.Ordinal)
                ? bound.Capabilities
                : bound.Capabilities with { Owner = owner };

        var traits = (repository as IDataRepositoryTraits)?.Traits;
        var query = repository as IQueryRepository<TEntity, TKey>;
        var hasQuery = query is { SupportsQuery: true };
        var bulkRead = repository as IBulkRead<TEntity, TKey>;
        var bulkWrite = repository as IBulkWrite<TEntity, TKey>;
        var bulkRemove = repository as IBulkRemove<TKey>;
        var fastCount = repository as IFastCount<TEntity, TKey>;
        var fastClear = repository as IFastClear;
        var nativeExpiry = repository as INativeExpiry<TEntity, TKey>;
        var partialWrite = repository as IPartialWrite<TEntity, TKey>;
        var revisioned = repository as IRevisionedWrite<TEntity, TKey>;
        var atomicBatch = repository as IAtomicBatch<TEntity, TKey>;
        var indexStore = repository as IIndexStore;
        var identity = repository as IStoreGeneratedIdentity;
        var conditionalWrite = repository as IConditionalWriteRepository<TEntity, TKey>;
        var conditionalDelete = repository as IConditionalDeleteRepository<TEntity, TKey>;
        var insertOnly = repository as IInsertOnlyRepository<TEntity, TKey>;
        var lexical = repository as ILexicalSearchRepository<TEntity, TKey>;

        return new DataCapabilities
        {
            Owner = owner ?? repository.GetType().Name,
            Primitive = false,
            Persistent = traits?.Persistent ?? false,
            Query = hasQuery,
            Linq = hasQuery,
            RawQuery = repository is IRawQueryRepository<TEntity, TKey>,
            FilterSupport = hasQuery ? query!.FilterSupport : FilterSupport.None,
            FilterExecution = hasQuery ? query!.FilterExecution : DefaultFilterExecution,
            BoundedPaging = hasQuery && query!.SupportsBoundedPaging,
            BoundedCandidates = repository is IBoundedQueryRepository<TEntity, TKey>,
            FastCount = fastCount is not null || (hasQuery && query!.SupportsFastCount),
            OptimizedCount = hasQuery && query!.SupportsOptimizedCount,
            Aggregate = repository is IAggregateRepository<TEntity, TKey>,
            Lexical = lexical is { SupportsLexical: true },
            Projection = hasQuery && query!.SupportsProjection,
            Counterpart = repository is ICounterpartQueryRepository,
            Instructions = repository is IInstructionExecutor<TEntity>,
            BulkRead = bulkRead is not null || (traits?.BulkRead ?? false),
            MaxReadKeys = bulkRead?.MaxKeys,
            BulkWrite = bulkWrite is not null || (traits?.BulkWrite ?? false),
            MaxWriteItems = bulkWrite?.MaxItems,
            ReportsWriteOutcomes = bulkWrite?.ReportsItemOutcomes ?? false,
            BulkRemove = bulkRemove is not null || (traits?.BulkRemove ?? false),
            MaxRemoveItems = bulkRemove?.MaxItems,
            ReportsRemoveOutcomes = bulkRemove?.ReportsItemOutcomes ?? false,
            AtomicBatch = atomicBatch is not null || (traits?.AtomicBatch ?? false),
            AtomicCommit = traits?.AtomicCommit ?? false,
            HeldTransaction = traits?.HeldTransaction ?? false,
            MutationOutcomes = repository is IMutationOutcomeRepository<TEntity, TKey> { SupportsMutationOutcomes: true },
            FastClear = fastClear is not null || (traits?.FastClear ?? false),
            ConditionalReplace = conditionalWrite is { SupportsConditionalReplace: true } || revisioned is not null,
            ConditionalDelete = conditionalDelete is { SupportsConditionalDelete: true } || revisioned is not null,
            InsertOnly = insertOnly is { SupportsInsertOnly: true },
            RevisionedWrite = revisioned is not null,
            PartialWrite = partialWrite is not null,
            NativeExpiry = nativeExpiry is not null || (traits?.NativeExpiry ?? false),
            IndexStore = indexStore is not null,
            StoreGeneratedIdentity = identity is not null && identity.CanGenerate(typeof(TKey)),
            RowScoped = (traits?.RowScoped ?? false) || (conditionalWrite is { SupportsConditionalReplace: true } && insertOnly is { SupportsInsertOnly: true }),
            ContainerScoped = traits?.ContainerScoped ?? false,
            DatabaseScoped = traits?.DatabaseScoped ?? false,
            SchemaInvestigation = traits?.SchemaInvestigation ?? false,
            ColumnsLayout = traits?.ColumnsLayout ?? false
        };
    }
}
