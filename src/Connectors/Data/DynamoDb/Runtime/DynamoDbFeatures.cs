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
    internal static readonly IReadOnlyList<string> All =
    [
        DataCapabilityIds.Persistency,
        DataCapabilityIds.QueryLinq,
        DataCapabilityIds.QueryFilter,
        DataCapabilityIds.QueryFilterExecution,
        DataCapabilityIds.WriteBulkUpsert,
        DataCapabilityIds.WriteBulkDelete,
        DataCapabilityIds.WriteConditionalReplace,
        DataCapabilityIds.IsolationRowScoped,
        DataCapabilityIds.IsolationContainerScoped,
        DataCapabilityIds.IsolationDatabaseScoped
    ];

    internal static readonly FilterExecutionProfile ScanProfile = new(FilterExecutionKind.Scan);

    internal static void Declare(IDataClaims claims)
    {
        foreach (var capability in All) claims.Capability(capability);
    }
}
