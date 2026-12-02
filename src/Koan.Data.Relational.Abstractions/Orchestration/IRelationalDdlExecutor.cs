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
    /// Whether the column the store holds is the one the mapping asked for, judged in the store's own terms.
    ///
    /// <para>A column type is a store convention, and only the store can compare it. Translating a
    /// column type either way is lossy - SQLite answers TEXT for a string, a date and a Guid alike, while MySQL
    /// distinguishes <c>varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin</c> from <c>varchar(255)</c> in a
    /// way no CLR type can express.</para>
    ///
    /// <para>Nullability is not asked here. Stores create their columns under different conventions (SQLite declares
    /// only its key NOT NULL, PostgreSQL declares every column NOT NULL, SQL Server and MySQL declare everything
    /// but the key nullable), so no store's convention is a rule another table must meet. The framework asks one
    /// thing of every store, in the orchestrator: a key column rejects an absent value.</para>
    ///
    /// <para>The framework also owns the rest of what surrounds this: which columns must exist, which carry
    /// identity, the order of the primary key, whether the store or the writer supplies a value, and whether a
    /// difference is fatal. This answers one question, and only the store can answer it.</para>
    ///
    /// <para>The default compares CLR type, which is right for a store describing its columns in those terms and
    /// harmless for one that describes nothing: an undescribed column never reaches here.</para>
    /// </summary>
    bool ColumnMatches(RelationalColumnDefinition expected, RelationalColumnState actual) =>
        actual.ClrType is not null && expected.ClrType == actual.ClrType;

    /// <summary>
    /// The table as the store holds it, or <see langword="null"/> when it does not hold it at all.
    ///
    /// <para>Absence and emptiness are the same answer here — no relational store keeps a table with no
    /// columns — so one read settles both existence and shape, and the two can never disagree.</para>
    /// </summary>
    Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default);

    /// <summary>The table as the store holds it, as fully as the store can say, for binding a table Koan did not create.
    /// Report-grade: never compared by ColumnMatches. Null when the table (or database) is absent. Never creates.
    ///
    /// <para>Where <see cref="Describe"/> may map a column to <see langword="null"/>, this describes every column the
    /// store holds, with <see cref="RelationalColumnState.NativeType"/>, <see cref="RelationalColumnState.Family"/>,
    /// <see cref="RelationalColumnState.HasDefault"/>, generation and projection as the catalog reports them (DATA-0183).
    /// The default answers <see cref="Describe"/>, so a store that has not implemented it reports only what it already
    /// describes.</para></summary>
    Task<RelationalTableShape?> DescribeCatalog(RelationalTableDefinition table, CancellationToken ct = default)
        => Describe(table, ct);

    Task Create(RelationalTableDefinition table, CancellationToken ct = default);

    Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default);

    /// <summary>
    /// Builds one index the mapping declared.
    ///
    /// <para>The default refuses, because the orchestrator only asks a store that answered
    /// <see cref="IRelationalStoreFeatures.SupportsMappedIndexes"/>. A store that says it can index and cannot
    /// spell one is a contradiction worth hearing about rather than a silently skipped index.</para>
    /// </summary>
    Task CreateIndex(RelationalTableDefinition table, RelationalIndexDefinition index, CancellationToken ct = default) =>
        throw new NotSupportedException(
            $"{GetType().Name} declares mapped-index support but cannot spell index '{index.Name}' for {table}.");

    /// <summary>
    /// The index the store holds for <paramref name="index"/> on <paramref name="table"/>, under the name
    /// <see cref="CreateIndex"/> would give it, or <see langword="null"/> when it holds none.
    ///
    /// <para>The orchestrator asks only to report: after building a tenant-scoped unique index it looks for the
    /// global one an earlier version built, so the operator can be told it is redundant and how to drop it
    /// (DATA-0150). Koan never drops it. The default answers <see langword="null"/>, which only means nothing is
    /// reported.</para>
    /// </summary>
    Task<RelationalIndexState?> FindIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        CancellationToken ct = default) =>
        Task.FromResult<RelationalIndexState?>(null);

    /// <summary>
    /// Builds the entity's lexical index, or brings one the store already holds to the declaration: a store whose
    /// index covers different values or another language replaces the structures, and the rows are indexed again by
    /// the rebuild verb. Idempotent for an index that already matches.
    ///
    /// <para>The default refuses, on the reasoning of <see cref="CreateIndex"/>: the orchestrator asks only a store that
    /// answered <see cref="IRelationalStoreFeatures.SupportsLexicalIndex"/>.</para>
    /// </summary>
    Task CreateLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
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
    /// Rebuilds a projected column the store already holds, so that it computes what the mapping now says.
    ///
    /// <para>This is the one column an existing table can be corrected into rather than merely told about. A
    /// projected column holds no value of its own — the store recomputes it from the structured root — so
    /// replacing one loses nothing, whatever it had drifted into. The orchestrator decides when that applies;
    /// this only spells it.</para>
    ///
    /// <para>The default refuses, on the same reasoning as <see cref="CreateIndex"/>: the orchestrator asks
    /// only a store that answered <see cref="IRelationalStoreFeatures.SupportsPersistedComputedColumns"/>, and
    /// a store that computes a column it cannot restate is a contradiction worth hearing about.</para>
    /// </summary>
    Task RebuildProjection(
        RelationalTableDefinition table,
        RelationalColumnDefinition column,
        CancellationToken ct = default) =>
        throw new NotSupportedException(
            $"{GetType().Name} computes projected columns but cannot restate '{column.Name}' for {table}.");
}
