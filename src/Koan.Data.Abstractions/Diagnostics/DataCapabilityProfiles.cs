using Koan.Data.Abstractions.Capabilities;

namespace Koan.Data.Abstractions;

/// <summary>The sole Data capability-to-primer-profile projection used by runtime and certification.</summary>
public static class DataCapabilityProfiles
{
    private static readonly IReadOnlyDictionary<string, string> Map =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [DataCapabilityIds.QueryString] = DataClaimProfiles.EntityPersistence,
            [DataCapabilityIds.QueryLinq] = DataClaimProfiles.EntityPersistence,
            [DataCapabilityIds.QueryFastCount] = DataClaimProfiles.EntityPersistence,
            [DataCapabilityIds.QueryOptimizedCount] = DataClaimProfiles.EntityPersistence,
            [DataCapabilityIds.QueryFilter] = DataClaimProfiles.EntityPersistence,
            [DataCapabilityIds.QueryFilterExecution] = DataClaimProfiles.EntityPersistence,
            [DataCapabilityIds.QueryProviderBoundedPaging] = DataClaimProfiles.ProviderBoundedPaging,
            [DataCapabilityIds.WriteBulkRead] = DataClaimProfiles.EntityPersistence,
            [DataCapabilityIds.WriteBulkUpsert] = DataClaimProfiles.EntityPersistence,
            [DataCapabilityIds.WriteBulkDelete] = DataClaimProfiles.EntityPersistence,
            [DataCapabilityIds.WriteAtomicBatch] = DataClaimProfiles.AtomicBatch,
            [DataCapabilityIds.WriteAtomicCommit] = DataClaimProfiles.AtomicCommit,
            [DataCapabilityIds.WriteHeldTransaction] = DataClaimProfiles.HeldTransaction,
            [DataCapabilityIds.WriteMutationOutcomes] = DataClaimProfiles.EntityPersistence,
            [DataCapabilityIds.WriteFastRemove] = DataClaimProfiles.EntityPersistence,
            [DataCapabilityIds.WriteConditionalReplace] = DataClaimProfiles.ConditionalReplace,
            [DataCapabilityIds.WriteConditionalDelete] = DataClaimProfiles.ConditionalDelete,
            [DataCapabilityIds.WriteRevisionedWrite] = DataClaimProfiles.EntityPersistence,
            [DataCapabilityIds.WritePartialWrite] = DataClaimProfiles.EntityPersistence,
            [DataCapabilityIds.IsolationRowScoped] = DataClaimProfiles.Isolation,
            [DataCapabilityIds.IsolationContainerScoped] = DataClaimProfiles.Isolation,
            [DataCapabilityIds.IsolationDatabaseScoped] = DataClaimProfiles.Isolation,
            [DataCapabilityIds.RetentionTtlIndex] = DataClaimProfiles.NativeTtl,
        };

    public static IReadOnlyDictionary<string, string> All => Map;

    public static bool TryGet(string capability, out string profile)
    {
        if (string.IsNullOrWhiteSpace(capability))
        {
            profile = null!;
            return false;
        }
        return Map.TryGetValue(capability, out profile!);
    }
}
