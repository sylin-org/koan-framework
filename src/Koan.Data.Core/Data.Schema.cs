using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Core.Diagnostics;

namespace Koan.Data.Core;

/// <summary>
/// The schema investigation (DATA-0183) the <c>Entity.Schema.Investigate</c> facade routes to: how the Entity binds its
/// store's schema on the route the ambient context selects, read from catalog metadata only.
/// </summary>
public static partial class Data<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    /// <summary>
    /// Investigates how this Entity binds its store's schema, from catalog metadata only: no row, no sample, no count,
    /// no DDL, no readiness and no provisioning (ruling Q4). A repository whose
    /// <see cref="DataCapabilities.SchemaInvestigation"/> is true answers through <see cref="DataInstructions.SchemaInvestigate"/>;
    /// any other answers with a report that says only the Entity's storage policy and that nothing was read.
    /// </summary>
    public static Task<SchemaInvestigationReport> InvestigateSchema(CancellationToken ct = default)
    {
        var repo = Service is DataService defaultService
            ? defaultService.GetRepositoryWithoutActivating<TEntity, TKey>()
            : Repo;
        var caps = DataCapabilities.For(repo, repo.GetType().Name);
        if (caps.SchemaInvestigation && repo is IInstructionExecutor<TEntity> exec)
            return exec.Execute<SchemaInvestigationReport>(new Instruction(DataInstructions.SchemaInvestigate), ct);
        return Task.FromResult(SchemaInvestigationFallback.Compose(typeof(TEntity), StoragePolicy, ResolveProviderName()));
    }
}
