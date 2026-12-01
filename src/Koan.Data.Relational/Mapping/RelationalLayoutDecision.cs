using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;

namespace Koan.Data.Relational.Mapping;

/// <summary>
/// The layout one relational repository serves its Entity in (DATA-0183). The storage policy is the one owner of the
/// decision; the relational spine adds only its own rule, that an explicit DATA-0110 map is never the Columns layout.
/// A repository is per (Entity, source), so the decision is immutable.
/// </summary>
internal sealed record RelationalLayoutDecision(StorageLayout Layout, string ReasonCode, EffectiveStoragePolicy Policy)
{
    internal static RelationalLayoutDecision Decide(Type entityType, DataSourcePlan source, MappingPlan? declared)
    {
        var policy = EffectiveStoragePolicy.Resolve(entityType, source);
        return declared is not null
            ? new(StorageLayout.Document, StoragePolicyCodes.LayoutExplicitMap, policy)
            : new(policy.Layout, policy.LayoutReason, policy);
    }
}
