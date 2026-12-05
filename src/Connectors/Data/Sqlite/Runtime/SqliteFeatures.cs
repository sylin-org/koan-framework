using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Relational.Linq;

namespace Koan.Data.Connector.Sqlite.Runtime;

internal static class SqliteFeatures
{
    internal static readonly IReadOnlyList<string> All =
    [
        DataCapabilityIds.Persistency,
        DataCapabilityIds.QueryLinq,
        DataCapabilityIds.QueryString,
        DataCapabilityIds.QueryProviderBoundedPaging,
        DataCapabilityIds.QueryFilter,
        DataCapabilityIds.QueryFilterExecution,
        DataCapabilityIds.QueryLexical,
        DataCapabilityIds.WriteBulkUpsert,
        DataCapabilityIds.WriteBulkDelete,
        DataCapabilityIds.WriteAtomicBatch,
        DataCapabilityIds.WriteAtomicCommit,
        DataCapabilityIds.WriteHeldTransaction,
        DataCapabilityIds.WriteMutationOutcomes,
        DataCapabilityIds.WriteFastRemove,
        DataCapabilityIds.WriteConditionalReplace,
        DataCapabilityIds.WriteConditionalDelete,
        DataCapabilityIds.WriteInsertOnly,
        DataCapabilityIds.IsolationRowScoped,
        DataCapabilityIds.IsolationContainerScoped,
        DataCapabilityIds.IsolationDatabaseScoped
    ];

    internal static void Declare(IDataClaims claims)
    {
        foreach (var capability in All) claims.Capability(capability);
    }

    // A scoped In past the parameters one statement binds is sliced by Koan (DATA-0162).
    internal static readonly FilterSupport SetBoundFilterSupport =
        RelationalFilterSupport.Default with { MaximumSetMembers = Infrastructure.Constants.MaximumParameters };
}
