using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;

namespace Koan.Data.Connector.Redis.Runtime;

internal static class RedisFeatures
{
    internal static void Declare(IDataClaims claims)
    {
        foreach (var capability in All) claims.Capability(capability);
    }

    private static readonly IReadOnlyList<string> All =
    [
        DataCapabilityIds.QueryLinq,
        DataCapabilityIds.QueryFilter,
        DataCapabilityIds.QueryFilterExecution,
        DataCapabilityIds.WriteBulkUpsert,
        DataCapabilityIds.WriteBulkDelete,
        DataCapabilityIds.WriteConditionalReplace,
        DataCapabilityIds.WriteFastRemove,
        DataCapabilityIds.RetentionTtlIndex,
        DataCapabilityIds.IsolationRowScoped,
        DataCapabilityIds.IsolationContainerScoped,
        DataCapabilityIds.IsolationDatabaseScoped
    ];
}
