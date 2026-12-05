using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Connector.Firebird.Runtime;

/// <summary>
/// Firebird's declared capabilities. Streaming is not announced: the adapter materializes bounded
/// pages and the fail-closed rejection for streams is the tested behavior (the AODB suite proves it).
/// Collection filter operators are deliberately absent — Firebird has no JSON functions — so the
/// coordinator routes them to the in-memory floor instead of asking the store to lie.
/// </summary>
internal static class FirebirdFeatures
{
    internal static readonly IReadOnlyList<string> All =
    [
        DataCapabilityIds.Persistency,
        DataCapabilityIds.QueryLinq,
        DataCapabilityIds.QueryString,
        DataCapabilityIds.QueryProviderBoundedPaging,
        DataCapabilityIds.QueryFilter,
        DataCapabilityIds.QueryFilterExecution,
        DataCapabilityIds.WriteBulkUpsert,
        DataCapabilityIds.WriteBulkDelete,
        DataCapabilityIds.WriteAtomicBatch,
        DataCapabilityIds.WriteAtomicCommit,
        DataCapabilityIds.WriteHeldTransaction,
        DataCapabilityIds.WriteFastRemove,
        DataCapabilityIds.WriteConditionalReplace,
        DataCapabilityIds.WriteConditionalDelete,
        DataCapabilityIds.WriteInsertOnly,
        DataCapabilityIds.IsolationRowScoped,
        DataCapabilityIds.IsolationContainerScoped,
        DataCapabilityIds.IsolationDatabaseScoped
    ];

    internal static readonly FilterSupport ScalarOnlyFilterSupport = new(
        ScalarOperators: new HashSet<FilterOperator>
        {
            FilterOperator.Eq, FilterOperator.Ne,
            FilterOperator.Gt, FilterOperator.Gte, FilterOperator.Lt, FilterOperator.Lte,
            FilterOperator.In, FilterOperator.Nin,
            FilterOperator.StartsWith, FilterOperator.EndsWith, FilterOperator.Contains,
            FilterOperator.Exists
        },
        CollectionOperators: new HashSet<FilterOperator>(),
        NestedPaths: false,
        IgnoreCase: false)
    {
        // A scoped In past the parameters one statement binds is sliced by Koan (DATA-0162).
        MaximumSetMembers = Infrastructure.Constants.MaximumParameters
    };

    internal static void Declare(IDataClaims claims)
    {
        foreach (var capability in All) claims.Capability(capability);
    }
}
