using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;

namespace Koan.Data.Relational.Npgsql;

public static class NpgsqlFeatures
{
    private static readonly IReadOnlyList<string> All =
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
        DataCapabilityIds.WriteMutationOutcomes,
        DataCapabilityIds.WriteFastRemove,
        DataCapabilityIds.WriteConditionalReplace,
        DataCapabilityIds.WriteConditionalDelete,
        DataCapabilityIds.WriteInsertOnly,
        DataCapabilityIds.IsolationRowScoped,
        DataCapabilityIds.IsolationContainerScoped,
        DataCapabilityIds.IsolationDatabaseScoped
    ];

    /// <summary>Declares the runtime's capabilities as a provider's claims.</summary>
    /// <param name="claims">The claim set the provider's factory describes itself into.</param>
    /// <param name="lexical">Whether the provider keeps a lexical index; PostgreSQL does, CockroachDB does not.</param>
    /// <param name="heldTransaction">Whether the provider supports held transactions; PostgreSQL does, CockroachDB does not.</param>
    public static void Declare(IDataClaims claims, bool lexical = false, bool heldTransaction = false)
    {
        foreach (var capability in All) claims.Capability(capability);
        if (lexical) claims.Capability(DataCapabilityIds.QueryLexical);
        if (heldTransaction) claims.Capability(DataCapabilityIds.WriteHeldTransaction);
    }
}
