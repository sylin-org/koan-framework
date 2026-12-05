namespace Koan.Data.Abstractions.Capabilities;

/// <summary>Canonical capability identifier strings projected for diagnostics, wire payloads, and claim sets.</summary>
public static class DataCapabilityIds
{
    public const string Persistency = "storage.persistency";

    public const string QueryString = "query.string";
    public const string QueryLinq = "query.linq";
    public const string QueryFastCount = "query.fastCount";
    public const string QueryOptimizedCount = "query.optimizedCount";
    public const string QueryFilter = "query.filter";
    public const string QueryFilterExecution = "query.filter.execution";
    public const string QueryProviderBoundedPaging = "query.paging.providerBounded";
    public const string QueryLexical = "query.lexical";
    public const string QueryProjection = "query.projection";
    public const string QueryAggregate = "query.aggregate";

    public const string WriteBulkRead = "write.bulkRead";
    public const string WriteBulkUpsert = "write.bulkUpsert";
    public const string WriteBulkDelete = "write.bulkDelete";
    public const string WriteAtomicBatch = "write.atomicBatch";
    public const string WriteAtomicCommit = "write.atomicCommit";
    public const string WriteHeldTransaction = "write.heldTransaction";
    public const string WriteMutationOutcomes = "write.mutationOutcomes";
    public const string WriteInsertOnly = "write.insertOnly";
    public const string WriteFastRemove = "write.fastRemove";
    public const string WriteConditionalReplace = "write.conditionalReplace";
    public const string WriteConditionalDelete = "write.conditionalDelete";
    public const string WriteRevisionedWrite = "write.revisionedWrite";
    public const string WritePartialWrite = "write.partialWrite";

    public const string IsolationRowScoped = "isolation.rowScoped";
    public const string IsolationContainerScoped = "isolation.containerScoped";
    public const string IsolationDatabaseScoped = "isolation.databaseScoped";

    public const string RetentionTtlIndex = "retention.ttlIndex";

    public const string SchemaInvestigation = "schema.investigation";
    public const string SchemaColumnsLayout = "schema.columnsLayout";

    /// <summary>Formats an isolation requirement for diagnostics messages.</summary>
    public static string? FormatIsolation(DataIsolationRequirement requirement) => requirement switch
    {
        DataIsolationRequirement.RowScoped => IsolationRowScoped,
        DataIsolationRequirement.ContainerScoped => IsolationContainerScoped,
        DataIsolationRequirement.DatabaseScoped => IsolationDatabaseScoped,
        _ => null
    };
}
