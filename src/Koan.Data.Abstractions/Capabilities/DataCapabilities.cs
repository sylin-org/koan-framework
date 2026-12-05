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
        var repoInterface = type.GetInterfaces().FirstOrDefault(static i =>
            i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDataRepository<,>));
        if (repoInterface is not null)
        {
            var args = repoInterface.GetGenericArguments();
            var builder = FromRepositoryMethod.MakeGenericMethod(args[0], args[1]);
            return (DataCapabilities)builder.Invoke(null, [repository, owner ?? type.Name])!;
        }

        return Empty(owner ?? type.Name);
    }

    private static readonly MethodInfo FromRepositoryMethod = typeof(DataCapabilities)
        .GetMethod(nameof(FromRepository), BindingFlags.Public | BindingFlags.Static)!;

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
