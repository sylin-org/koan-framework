namespace Koan.Data.Relational.Orchestration;

using Koan.Data.Abstractions.Sources;

/// <summary>Immutable schema decisions for one provider/source route.</summary>
public sealed record RelationalSchemaPolicy
{
    public RelationalDdlPolicy Ddl { get; init; } = RelationalDdlPolicy.AutoCreate;
    public RelationalSchemaMatchingMode Matching { get; init; } = RelationalSchemaMatchingMode.Relaxed;
    public bool AllowProductionDdl { get; init; }
    public string DefaultSchema { get; init; } = "dbo";
    public StorageLifecycle StorageLifecycle { get; init; } = StorageLifecycle.Managed;
    public DataSourceAccess Access { get; init; } = DataSourceAccess.ReadWrite;

    /// <summary>Who shapes the route's table (DATA-0183). <see cref="RelationalTableOwnership.Foreign"/> forbids every
    /// create, alter, index, rebuild and truncate; <see cref="RelationalTableOwnership.Unspecified"/> keeps today's behaviour.</summary>
    public RelationalTableOwnership TableOwnership { get; init; } = RelationalTableOwnership.Unspecified;

    /// <summary>Whether the target container is a partition of its entity rather than the root container.</summary>
    public bool Partitioned { get; init; }
}
