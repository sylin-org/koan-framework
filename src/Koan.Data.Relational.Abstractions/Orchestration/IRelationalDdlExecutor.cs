using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Relational.Orchestration;

/// <summary>
/// The grammar half of relational schema work: how one store spells a table, a column, and an index.
///
/// <para>Everything an adapter contributes here is words. Whether a table may be created at all, which columns
/// the mapping implies, which indexes are worth building, whether the environment consents to automatic DDL —
/// those are decided once by the relational schema orchestrator and are not an adapter's to answer
/// (DATA-0119).</para>
///
/// <para>Every member takes the table it acts on, and the owner calls every member; there are no conveniences
/// layered over one another. A default that renders a value the wrong way is worse than no default at all —
/// the previous shape spelled a JSON path as <c>$.a.b</c> for every store, while each dialect's own reads spell
/// it otherwise, so an index built through it was one the planner would never choose.</para>
///
/// <para>An executor speaks over a connection its adapter has already opened, and lives for one schema
/// operation. Opening is a connection concern and stays with the adapter: whether a SQLite file may be created,
/// what a failed open means for an external lifecycle, and how a pool is reached are not schema questions.</para>
///
/// <para>Every member is asynchronous because provisioning is I/O against a live connection, and the four
/// adapters that do this work were already async throughout.</para>
///
/// <para><b>Concurrency (Decision E, v2.1).</b> Replicas share a store, and each one's orchestrator describes the table
/// before it mutates, outside any lock, so another replica can make the same change between the look and the act. Every
/// mutating member - <see cref="Create"/>, <see cref="AddColumn"/>, <see cref="CreateIndex"/>,
/// <see cref="CreateLexicalIndex"/> and <see cref="RebuildProjection"/> - must therefore be safe when another replica
/// runs it concurrently against the same table: either the statement is itself idempotent (<c>IF NOT EXISTS</c>), or the
/// member re-inspects the catalog under a store-level write or advisory lock and changes only what it still finds
/// missing. A change another replica already made identically is success, never a failure. Inside an ambient atomic
/// commit the commit's transaction is that lock. SQLite and DuckDB meet this rule in v2.1; the server adapters are
/// certified against it in the v2.2 container certification.</para>
/// </summary>
public interface IRelationalDdlExecutor
{
    /// <summary>
    /// The table as the store holds it, or <see langword="null"/> when it does not hold it at all.
    ///
    /// <para>Absence and emptiness are the same answer here — no relational store keeps a table with no
    /// columns — so one read settles both existence and shape, and the two can never disagree.</para>
    /// </summary>
    Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default);

    Task Create(RelationalTableDefinition table, CancellationToken ct = default);

    Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default);

    /// <summary>
    /// Builds or replaces one index the mapping declared. When <paramref name="replace"/> is <see langword="true"/>,
    /// the existing drifted index is dropped and recreated in one provisioning step.
    /// </summary>
    Task CreateIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        bool replace = false,
        CancellationToken ct = default) =>
        throw new NotSupportedException(
            $"{GetType().Name} declares mapped-index support but cannot spell index '{index.Name}' for {table}.");

    /// <summary>Drops <paramref name="index"/> from <paramref name="table"/>.</summary>
    Task DropIndex(
        RelationalTableDefinition table,
        IndexName index,
        CancellationToken ct = default) =>
        throw new NotSupportedException(
            $"{GetType().Name} cannot spell index drop '{index.Value}' for {table}.");

    /// <summary>
    /// Builds the entity's lexical index, or replaces it when <paramref name="replace"/> is <see langword="true"/>.
    /// </summary>
    Task CreateLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        bool replace = false,
        CancellationToken ct = default) =>
        throw new NotSupportedException(
            $"{GetType().Name} declares lexical-index support but cannot spell index '{lexical.Name}' for {table}.");

    /// <summary>
    /// Whether the store holds the lexical index <see cref="CreateLexicalIndex"/> would build for this declaration.
    /// The default answers false, which validation reports as unverified; only a store that builds one answers.
    /// </summary>
    Task<bool> HasLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default) =>
        Task.FromResult(false);

    /// <summary>
    /// Reads persisted index/lexical stamps from the shared <c>__koan_store</c> stamp table for
    /// <paramref name="slots"/>, or returns <see langword="null"/> when this executor does not participate in stamp
    /// tracking. Returns an empty dictionary when the stamp table does not yet exist.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>?> ReadStamps(
        string schema,
        IReadOnlyList<string> slots,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<string, string>?>(null);

    /// <summary>Writes or updates <paramref name="stamp"/> for <paramref name="slot"/> in <c>__koan_store</c>.</summary>
    Task WriteStamp(
        string schema,
        string slot,
        string stamp,
        CancellationToken ct = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Rebuilds a projected column the store already holds, so that it computes what the mapping now says.
    ///
    /// <para>This is the one column an existing table can be corrected into rather than merely told about. A
    /// projected column holds no value of its own — the store recomputes it from the structured root — so
    /// replacing one loses nothing, whatever it had drifted into. The orchestrator decides when that applies;
    /// this only spells it.</para>
    ///
    /// <para>The default refuses, on the same reasoning as <see cref="CreateIndex"/>: the orchestrator asks
    /// only a store that answered supports persisted computed columns, and
    /// a store that computes a column it cannot restate is a contradiction worth hearing about.</para>
    /// </summary>
    Task RebuildProjection(
        RelationalTableDefinition table,
        RelationalColumnDefinition column,
        CancellationToken ct = default) =>
        throw new NotSupportedException(
            $"{GetType().Name} computes projected columns but cannot restate '{column.Name}' for {table}.");
}
