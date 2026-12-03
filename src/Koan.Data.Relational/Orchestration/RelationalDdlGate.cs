using Koan.Core.Nodes;

namespace Koan.Data.Relational.Orchestration;

/// <summary>
/// Whether a relational source may create storage objects. The environment's half of the decision is core's
/// <see cref="ProvisioningGate"/>, the one answer to "may this host create things"; this type adds only what a
/// relational source says about itself.
/// </summary>
public static class RelationalDdlGate
{
    /// <summary>
    /// Whether a source may create storage objects: a Managed + ReadWrite source whose DDL policy is AutoCreate, where
    /// <see cref="ProvisioningGate"/> allows with the source's <c>AllowProductionDdl</c>. The store marker (DATA-0148) is
    /// created under exactly this consent, like a table.
    /// </summary>
    public static bool MayCreate(
        AdapterGraph graph,
        Koan.Data.Abstractions.Sources.DataSourcePlan plan,
        RelationalDdlPolicy ddl,
        bool consent) =>
        plan.StorageLifecycle == Koan.Data.Abstractions.Sources.StorageLifecycle.Managed &&
        plan.Access == Koan.Data.Abstractions.Sources.DataSourceAccess.ReadWrite &&
        ddl == RelationalDdlPolicy.AutoCreate &&
        ProvisioningGate.Allows(graph, consent);
}
