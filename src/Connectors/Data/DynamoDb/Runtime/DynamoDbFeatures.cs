using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// DynamoDB's declared capabilities, and nothing more. DynamoDB itself performs no filtering, ordering, or
/// paging for this adapter: every query is a complete, consistent <c>Scan</c> (following
/// <c>LastEvaluatedKey</c> to exhaustion), and the adapter evaluates the full filter set — framework-managed
/// isolation fields included — with the framework's own evaluators, then orders and pages with the framework
/// sorter. That is declared truthfully as <see cref="FilterExecutionKind.Scan"/> with
/// <c>MaterializedAllCandidates</c> on every receipt, which is exactly what keeps the row-isolation predicate
/// enforced inside the adapter instead of in caller memory. No FilterExpression is pushed (a wrong one is worse
/// than a correct scan), streams are not announced (no provider-bounded cursor is exposed), and batches ride
/// BatchWriteItem, which commits per item, so no atomicity is claimed.
/// </summary>
internal static class DynamoDbFeatures
{
    internal static readonly IReadOnlyList<Capability> All =
    [
        DataCaps.Persistency,
        DataCaps.Query.Linq,
        DataCaps.Query.Filter,
        DataCaps.Query.FilterExecution,
        DataCaps.Write.BulkUpsert,
        DataCaps.Write.BulkDelete,
        DataCaps.Write.ConditionalReplace,
        DataCaps.Isolation.RowScoped,
        DataCaps.Isolation.ContainerScoped,
        DataCaps.Isolation.DatabaseScoped
    ];

    internal static readonly FilterExecutionProfile ScanProfile = new(FilterExecutionKind.Scan);

    internal static void Declare(IDataClaims claims)
    {
        foreach (var capability in All) claims.Capability(capability);
    }

    internal static void Describe(ICapabilities capabilities)
    {
        foreach (var capability in All) capabilities.Add(capability);
        capabilities
            .Add(DataCaps.Query.Filter, FilterSupport.Full)
            .Add(DataCaps.Query.FilterExecution, ScanProfile);
    }
}
