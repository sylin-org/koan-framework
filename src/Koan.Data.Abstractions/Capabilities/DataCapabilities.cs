using System.Reflection;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Sorting;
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
    /// <summary>The orders the store judges whole, with their seek and take (READ-WINDOW §3).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WindowSupport Window { get; init; } = WindowSupport.None;
    /// <summary>The store judges the identity order, so it seeks and takes bounded pages; derived from <see cref="Window"/>.</summary>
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

    /// <summary>Returns the bound capabilities of <paramref name="repository"/> when it implements <see cref="IHasDataCapabilities"/>; empty otherwise.</summary>
    public static DataCapabilities For(object repository, string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository is IHasDataCapabilities bound)
            return string.IsNullOrWhiteSpace(owner) || string.Equals(bound.Capabilities.Owner, owner, StringComparison.Ordinal)
                ? bound.Capabilities
                : bound.Capabilities with { Owner = owner };

        return Empty(owner ?? repository.GetType().Name);
    }
}
