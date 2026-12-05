using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Relational.Linq;

namespace Koan.Data.Connector.SqlServer.Runtime;

internal static class SqlServerFeatures
{
    private static readonly string[] All =
    [
        DataCapabilityIds.Persistency,
        DataCapabilityIds.QueryLinq, DataCapabilityIds.QueryString, DataCapabilityIds.QueryFastCount,
        DataCapabilityIds.QueryProviderBoundedPaging, DataCapabilityIds.QueryFilter, DataCapabilityIds.QueryFilterExecution,
        DataCapabilityIds.WriteBulkUpsert, DataCapabilityIds.WriteBulkDelete, DataCapabilityIds.WriteAtomicBatch,
        DataCapabilityIds.WriteAtomicCommit, DataCapabilityIds.WriteHeldTransaction,
        DataCapabilityIds.WriteFastRemove, DataCapabilityIds.WriteConditionalReplace,
        DataCapabilityIds.WriteConditionalDelete, DataCapabilityIds.WriteInsertOnly,
        DataCapabilityIds.IsolationRowScoped, DataCapabilityIds.IsolationContainerScoped, DataCapabilityIds.IsolationDatabaseScoped
    ];

    public static void Declare(IDataClaims claims)
    {
        foreach (var capability in All) claims.Capability(capability);
    }

    // A scoped In past the parameters one statement binds is sliced by Koan (DATA-0162).
    internal static readonly FilterSupport SetBoundFilterSupport =
        // A scoped slice leaves room in the statement for the scope's own parameters, so it stays a parameter list.
        RelationalFilterSupport.Default with { MaximumSetMembers = Infrastructure.Constants.MaximumParameters - 100 };
}
