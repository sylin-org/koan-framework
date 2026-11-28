using System.Collections.Concurrent;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Orchestration;
using Microsoft.Data.Sqlite;

namespace Koan.Data.Connector.Sqlite.Runtime;

/// <summary>
/// The lexical facet: a ranked search over the entity's FTS5 table joined back to its row, a rebuild that re-derives
/// every entry from the rows, and a status that compares what the index covers with what the table holds.
/// </summary>
internal sealed partial class SqliteRepository<TEntity, TKey> : ILexicalSearchRepository<TEntity, TKey>
{
    // The tables (one per partition) whose index this repository has seen the store hold; a search or a rebuild asks
    // the schema once and never again after the first success.
    private readonly ConcurrentDictionary<string, byte> _lexicalHeld = new(StringComparer.Ordinal);

    public async Task<IReadOnlyList<LexicalMatch<TKey>>> Search(LexicalQuery query, Filter? scope, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var plan = Plan();
        _ = RequireLexical(plan);
        await Ready(plan, ct).ConfigureAwait(false);
        await RequireIndex(plan, ct).ConfigureAwait(false);
        var (where, values) = Where(plan, scope);
        var index = SqliteDialect.Quote(SqliteLexical.IndexName(plan.Table));
        var parameters = new SqlParameters();
        // bm25 is lower-is-better; the score answered is its negation so that, as on every store, higher ranks first.
        // FTS5's auxiliary functions and MATCH name the virtual table itself, never an alias of it.
        var select = $"SELECT {plan.Select}, -bm25({index}) AS koan_score";
        if (query.Snippet is { } snippet)
        {
            select += $", snippet({index}, -1, @open, @close, @gap, @words) AS koan_snippet";
            parameters.Add("open", snippet.Open);
            parameters.Add("close", snippet.Close);
            parameters.Add("gap", "…");
            parameters.Add("words", snippet.Words);
        }
        parameters.Add("match", SqliteLexical.Match(query));
        AddPositionalParameters(parameters, values, "p");
        var sql =
            $"{select} FROM {index} JOIN {plan.QualifiedTable} AS koan_row ON koan_row.rowid = {index}.rowid " +
            $"WHERE {index} MATCH @match" + (where is null ? string.Empty : $" AND ({where})") +
            $" ORDER BY bm25({index}), {string.Join(", ", plan.IdentityRoots.Select(static root => $"koan_row.{SqliteDialect.Quote(root)}"))}" +
            $" LIMIT {query.Limit} OFFSET {query.Offset}";

        // SQLite FTS5 raises SQLITE_SCHEMA (17, "vtable constructor failed") if another connection bumps the schema
        // cookie while the virtual table initializes; re-preparing on a fresh session succeeds once settled.
        for (var attempt = 0; ; attempt++)
        {
            await using var session = await OpenSession(ct).ConfigureAwait(false);
            try
            {
                return await AdoCommands.QueryEntitiesAsync(
                    session.Connection,
                    sql,
                    parameters,
                    session.Transaction,
                    reader =>
                    {
                        var score = reader.GetOrdinal("koan_score");
                        var excerpt = query.Snippet is null ? -1 : reader.GetOrdinal("koan_snippet");
                        var entity = plan.Hydrate(reader);
                        return new LexicalMatch<TKey>(
                            entity.Id,
                            reader.GetDouble(score),
                            excerpt < 0 || reader.IsDBNull(excerpt) ? null : reader.GetString(excerpt));
                    },
                    ct).ConfigureAwait(false);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 17 && attempt < 2)
            {
            }
        }
    }

    public async Task<long> Rebuild(CancellationToken ct = default)
    {
        var plan = Plan();
        _ = RequireLexical(plan);
        await Ready(plan, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "lexical rebuild");
        await RequireIndex(plan, ct).ConfigureAwait(false);
        var index = SqliteDialect.Quote(SqliteLexical.IndexName(plan.Table));
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        await ExecuteNonQuery(session, $"INSERT INTO {index}({index}) VALUES ('rebuild')", parameters: null, ct)
            .ConfigureAwait(false);
        return await ExecuteScalarInt64(
            session,
            $"SELECT COUNT(1) FROM {SqliteDialect.Quote(SqliteLexical.DocumentSizeName(plan.Table))}",
            parameters: null,
            ct).ConfigureAwait(false);
    }

    public async Task<LexicalIndexStatus> Status(CancellationToken ct = default)
    {
        var plan = Plan();
        var lexical = RequireLexical(plan);
        await Ready(plan, ct).ConfigureAwait(false);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        await using var ddl = Ddl(plan);
        var schema = Schema.Plan(plan.Mapping, SqliteStoreFeatures.Instance, SchemaPolicy);
        var definition = schema.Lexical!;
        var exists = await ddl.HasLexicalIndex(schema.Table, definition, ct).ConfigureAwait(false);
        var rows = await ExecuteScalarInt64(session, $"SELECT COUNT(1) FROM {plan.QualifiedTable}", parameters: null, ct)
            .ConfigureAwait(false);
        var indexed = exists
            ? await ExecuteScalarInt64(
                session,
                $"SELECT COUNT(1) FROM {SqliteDialect.Quote(SqliteLexical.DocumentSizeName(plan.Table))}",
                parameters: null,
                ct).ConfigureAwait(false)
            : 0;
        return new LexicalIndexStatus(
            Infrastructure.Constants.Provider, definition.Fields, lexical.Language, exists, rows, indexed, exists && indexed == rows);
    }

    /// <summary>
    /// Confirms the store holds the index before it is queried, so a route whose DDL policy did not build it refuses
    /// with the correction rather than failing on a missing table. Asked once per table; held afterwards.
    /// </summary>
    private async Task RequireIndex(RelationalEntityPlan<TEntity, TKey> plan, CancellationToken ct)
    {
        if (_lexicalHeld.ContainsKey(plan.Target)) return;
        using var turn = await EnterTransactionTurn(ct).ConfigureAwait(false);
        await using var ddl = Ddl(plan);
        var schema = Schema.Plan(plan.Mapping, SqliteStoreFeatures.Instance, SchemaPolicy);
        if (!await ddl.HasLexicalIndex(schema.Table, schema.Lexical!, ct).ConfigureAwait(false))
            throw new NotSupportedException(
                $"{typeof(TEntity).Name} declares [Searchable] properties, but route '{_route.Source}' on provider " +
                $"'{Infrastructure.Constants.Provider}' does not hold its lexical index '{schema.Lexical!.Name}' (the FTS5 table " +
                $"'{SqliteLexical.IndexName(plan.Table)}', its source view and its triggers). Allow DDL on the route " +
                $"({Infrastructure.Constants.Configuration.Keys.DdlPolicy}=AutoCreate) so the next use creates it, or create " +
                "the structures yourself.");
        _lexicalHeld.TryAdd(plan.Target, 0);
    }

    private static MappingLexicalPlan RequireLexical(RelationalEntityPlan<TEntity, TKey> plan) =>
        plan.Mapping.Lexical ?? throw new NotSupportedException(
            $"{typeof(TEntity).Name} declares no [Searchable] property. Place [Searchable] on the string properties to search.");
}
