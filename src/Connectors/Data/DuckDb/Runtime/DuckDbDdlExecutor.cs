using System.Globalization;
using System.Text;
using Koan.Data.Abstractions;
using Koan.Data.Relational;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using DuckDB.NET.Data;

namespace Koan.Data.Connector.DuckDb.Runtime;

/// <summary>
/// How DuckDB spells a table, a column and an index. Every decision behind these words belongs to the
/// schema orchestrator; this supplies the grammar and owns the connections the grammar is spoken over.
///
/// <para>DuckDB creates a missing database on open, so describing and mutating are not the same act here.
/// Describing opens non-creating and reports an unreachable database as an absent table, which is
/// literally true and keeps a look from becoming a write. Only the mutating members open a connection
/// that may create the file, and the orchestrator does not call them until consent has been
/// established.</para>
///
/// <para>Generated identity is the one place the engine wants more than SQLite gives: a server-side
/// sequence backs the column (<c>DEFAULT nextval(...)</c>), and <c>RETURNING</c> hands the value back —
/// verified in the ANL-0 spike, along with every ALTER this executor relies on except constraint
/// changes, which DuckDB does not offer and the schema policy never asks for.</para>
/// </summary>
internal sealed class DuckDbDdlExecutor(
    DuckDbRoute route,
    DuckDbConnections connections,
    IRelationalDialect dialect) : IRelationalDdlExecutor, IAsyncDisposable
{
    private DuckDBConnection? _writer;
    private DuckDBTransaction? _writerTransaction;
    private bool _ownsWriter;
    private static readonly AsyncLocal<DuckDbIndexMetrics?> CurrentMetrics = new();

    internal int IndexCreations { get; private set; }
    internal int IndexRebuilds { get; private set; }

    internal enum IndexOutcome
    {
        Unchanged,
        Created,
        Rebuilt
    }

    internal static IDisposable CaptureIndexMetrics(out DuckDbIndexMetrics metrics)
    {
        var previous = CurrentMetrics.Value;
        var current = new DuckDbIndexMetrics();
        CurrentMetrics.Value = current;
        metrics = current;
        return new MetricsScope(previous);
    }

    internal static bool EquivalentForTest(string actual, string expected) => Equivalent(actual, expected);

    internal static string NormalizeIndexSqlForTest(string sql) => NormalizeIndexSql(sql);

    private sealed class MetricsScope(DuckDbIndexMetrics? previous) : IDisposable
    {
        public void Dispose() => CurrentMetrics.Value = previous;
    }

    public async Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default)
    {
        var unit = connections.CurrentUnit(route.ConnectionString, route.Source);
        DuckDBConnection? owned = null;
        if (unit is null)
        {
            try
            {
                // Create's non-creating refusal (a file that does not exist) and an open failure mean the same
                // thing here: nothing was described because there is nothing to describe yet.
                owned = connections.Create(route.ConnectionString, route.Source, nonCreating: true);
                await owned.OpenAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is FileNotFoundException or IOException or DuckDBException)
            {
                if (owned is not null) await owned.DisposeAsync().ConfigureAwait(false);
                return null;
            }
        }

        await using var _ = owned;
        var connection = owned ?? (DuckDBConnection)unit!.Connection;
        var transaction = (DuckDBTransaction?)unit?.Transaction;
        return await ((IRelationalDdl)dialect).Describe(connection, table, transaction, ct).ConfigureAwait(false);
    }

    public async Task Create(RelationalTableDefinition table, CancellationToken ct = default)
    {
        foreach (var statement in ((IRelationalDdl)dialect).CreateTable(table))
            await Execute(statement.Text, ct).ConfigureAwait(false);
    }

    public Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default) =>
        // Never NOT NULL: DuckDB refuses to add one to a populated table without a default, and the only
        // columns this store declares NOT NULL are identity columns, which cannot arrive after the table.
        Execute(((IRelationalDdl)dialect).AddColumn(table, column).Text, ct);

    public async Task CreateIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        CancellationToken ct = default)
    {
        // The index expression is the dialect's own read, so it matches what queries emit character for
        // character; a spelling of its own here would build an index the planner never uses.
        var expressions = index.Parts
            .Select(part => dialect.ReadPath(part.Path, MappingValueShape.Scalar, part.PhysicalType))
            .ToArray();
        var connection = await Writer(ct).ConfigureAwait(false);
        var outcome = await EnsureIndexCore(
            connection,
            _writerTransaction,
            table.ToString() ?? table.Name,
            table.Name,
            index.Name,
            index.Unique,
            expressions,
            ct).ConfigureAwait(false);
        RecordOutcome(outcome);
    }

    internal static async Task<IndexOutcome> EnsureIndexForTest(
        DuckDBConnection connection,
        string tableName,
        string indexName,
        bool unique,
        IReadOnlyList<string> expressions,
        CancellationToken ct = default)
    {
        var outcome = await EnsureIndexCore(
            connection,
            transaction: null,
            tableDisplay: tableName,
            tableName: tableName,
            indexName: indexName,
            unique: unique,
            expressions: expressions,
            ct: ct).ConfigureAwait(false);
        RecordMetrics(outcome);
        return outcome;
    }

    private static async Task<IndexOutcome> EnsureIndexCore(
        DuckDBConnection connection,
        DuckDBTransaction? transaction,
        string tableDisplay,
        string tableName,
        string indexName,
        bool unique,
        IReadOnlyList<string> expressions,
        CancellationToken ct)
    {
        var head = $"CREATE {(unique ? "UNIQUE " : string.Empty)}INDEX ";
        var body = $"{DuckDbProvider.QuoteIdentifier(indexName)} ON {DuckDbProvider.QuoteIdentifier(tableName)} " +
                   $"({string.Join(", ", expressions)})";
        var expected = head + body;

        var (owner, actual) = await Inspect(connection, transaction, indexName, ct).ConfigureAwait(false);
        if (owner is not null && !string.Equals(owner, tableName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Index '{indexName}' for {tableDisplay} is already owned by DuckDB table '{owner}'. " +
                "DuckDB index names are schema-wide; choose a name unique across containers.");
        if (actual is not null && Equivalent(actual, expected)) return IndexOutcome.Unchanged;

        // IF NOT EXISTS (Decision E): the inspection above is not a lock, so a second writer sharing the database may
        // create the same index between it and this statement; that is its identical work, not a failure. The
        // comparison above reads the clause away, so a catalog that keeps the statement as written still matches.
        var create = head + IfNotExists + body;

        // One statement, so a stale index is never dropped without its replacement being written.
        await Execute(
            connection,
            transaction,
            actual is null ? create : $"DROP INDEX IF EXISTS {DuckDbProvider.QuoteIdentifier(indexName)}; {create}",
            ct).ConfigureAwait(false);
        return actual is null ? IndexOutcome.Created : IndexOutcome.Rebuilt;
    }

    private void RecordOutcome(IndexOutcome outcome)
    {
        switch (outcome)
        {
            case IndexOutcome.Created:
                IndexCreations++;
                break;
            case IndexOutcome.Rebuilt:
                IndexRebuilds++;
                break;
        }
        RecordMetrics(outcome);
    }

    private static void RecordMetrics(IndexOutcome outcome)
    {
        switch (outcome)
        {
            case IndexOutcome.Created:
                CurrentMetrics.Value?.RecordCreation();
                break;
            case IndexOutcome.Rebuilt:
                CurrentMetrics.Value?.RecordRebuild();
                break;
        }
    }

    private const string IfNotExists = "IF NOT EXISTS ";

    public async ValueTask DisposeAsync()
    {
        if (_writer is null) return;
        if (_ownsWriter) await _writer.DisposeAsync().ConfigureAwait(false);
        _writer = null;
        _writerTransaction = null;
    }

    private async Task<DuckDBConnection> Writer(CancellationToken ct)
    {
        if (_writer is not null) return _writer;
        if (connections.CurrentUnit(route.ConnectionString, route.Source) is { } unit)
        {
            _writerTransaction = (DuckDBTransaction)unit.Transaction;
            _ownsWriter = false;
            return _writer = (DuckDBConnection)unit.Connection;
        }
        connections.PrepareManaged(route.ConnectionString);
        var connection = connections.Create(route.ConnectionString, route.Source);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            _ownsWriter = true;
            return _writer = connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<(string? Owner, string? Sql)> Inspect(
        DuckDBConnection connection,
        DuckDBTransaction? transaction,
        string index,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT table_name, sql FROM duckdb_indexes() WHERE index_name = $name";
        command.Parameters.Add(new DuckDBParameter("name", index));
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return (null, null);
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
    }

    private async Task Execute(string sql, CancellationToken ct)
    {
        var connection = await Writer(ct).ConfigureAwait(false);
        await Execute(connection, _writerTransaction, sql, ct).ConfigureAwait(false);
    }

    private static async Task Execute(
        DuckDBConnection connection,
        DuckDBTransaction? transaction,
        string sql,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static bool Equivalent(string left, string right) =>
        string.Equals(NormalizeIndexSql(left), NormalizeIndexSql(right), StringComparison.Ordinal);

    /// <summary>
    /// Canonicalizes a <c>CREATE INDEX</c> statement into a token-normalized form so Koan's fully quoted DDL
    /// matches DuckDB's re-serialized <c>duckdb_indexes().sql</c> AST output without weakening case sensitivity
    /// inside JSON path literals or conflating dotted/hashed identifiers.
    /// </summary>
    private static string NormalizeIndexSql(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) return string.Empty;

        var tokens = TokenizeIndexSql(sql);
        while (tokens.Count > 0 && tokens[^1].Kind == SqlTokenKind.Semicolon)
            tokens.RemoveAt(tokens.Count - 1);

        if (tokens.Count == 0) return string.Empty;

        // Strip IF NOT EXISTS directly after INDEX in the header.
        var firstParen = FindFirstOpenParen(tokens);
        var headerEnd = firstParen >= 0 ? firstParen : tokens.Count;
        var indexWord = FindWordInRange(tokens, 0, headerEnd - 1, "INDEX");
        if (indexWord >= 0 &&
            indexWord + 3 < headerEnd &&
            IsWord(tokens[indexWord + 1], "IF") &&
            IsWord(tokens[indexWord + 2], "NOT") &&
            IsWord(tokens[indexWord + 3], "EXISTS"))
        {
            tokens.RemoveRange(indexWord + 1, 3);
            headerEnd -= 3;
        }

        // Strip optional main. schema qualification directly after ON.
        var afterIndex = indexWord >= 0 ? indexWord + 2 : 0;
        var onWord = FindWordInRange(tokens, afterIndex, headerEnd - 1, "ON");
        if (onWord >= 0 &&
            onWord + 3 < headerEnd &&
            IsWord(tokens[onWord + 1], "MAIN") &&
            tokens[onWord + 2].Kind == SqlTokenKind.Dot)
        {
            tokens.RemoveRange(onWord + 1, 2);
            headerEnd -= 2;
        }

        // Locate the index expression list: ON <table> ( expr1, expr2, ... )
        onWord = FindWordInRange(tokens, afterIndex, headerEnd - 1, "ON");
        var listOpen = onWord >= 0 &&
                       onWord + 2 < tokens.Count &&
                       tokens[onWord + 2].Kind == SqlTokenKind.OpenParen
            ? onWord + 2
            : -1;
        var listClose = listOpen >= 0 ? FindMatchingParen(tokens, listOpen, tokens.Count - 1) : -1;

        var normalized = new List<SqlToken>(tokens.Count);
        if (listOpen >= 0 && listClose > listOpen)
        {
            for (var i = 0; i <= listOpen; i++)
                normalized.Add(tokens[i]);
            AppendCommaList(tokens, listOpen + 1, listClose - 1, normalized);
            normalized.Add(tokens[listClose]);
            if (listClose + 1 < tokens.Count)
                AppendNormalizedRange(tokens, listClose + 1, tokens.Count - 1, unwrapOuter: false, normalized);
        }
        else
        {
            AppendNormalizedRange(tokens, 0, tokens.Count - 1, unwrapOuter: false, normalized);
        }

        return FormatCanonical(normalized);
    }

    private enum SqlTokenKind
    {
        Word,
        StringLiteral,
        Number,
        OpenParen,
        CloseParen,
        Comma,
        Dot,
        Semicolon,
        Operator
    }

    private readonly record struct SqlToken(SqlTokenKind Kind, string Value);

    private static readonly HashSet<string> NonFunctionWords = new(StringComparer.Ordinal)
    {
        "AND", "OR", "NOT", "IN", "IS", "LIKE", "ILIKE", "SIMILAR", "BETWEEN",
        "CASE", "WHEN", "THEN", "ELSE", "ON", "WHERE", "OVER", "FILTER", "AS", "EXISTS"
    };

    private static List<SqlToken> TokenizeIndexSql(string sql)
    {
        var tokens = new List<SqlToken>();
        var i = 0;
        while (i < sql.Length)
        {
            var ch = sql[i];
            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            if (ch == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                i += 2;
                while (i < sql.Length && sql[i] != '\n') i++;
                continue;
            }

            if (ch == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < sql.Length && !(sql[i] == '*' && sql[i + 1] == '/')) i++;
                i = Math.Min(sql.Length, i + 2);
                continue;
            }

            if (ch == '\'')
            {
                var start = i++;
                while (i < sql.Length)
                {
                    if (sql[i] == '\'')
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == '\'')
                        {
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    i++;
                }
                // Preserve exact case and characters inside single-quoted literals (JSON keys are case-sensitive).
                tokens.Add(new SqlToken(SqlTokenKind.StringLiteral, sql[start..i]));
                continue;
            }

            if (ch == '"')
            {
                i++;
                var ident = new StringBuilder();
                while (i < sql.Length)
                {
                    if (sql[i] == '"')
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == '"')
                        {
                            ident.Append('"');
                            i += 2;
                            continue;
                        }
                        i++;
                        break;
                    }
                    ident.Append(sql[i]);
                    i++;
                }
                tokens.Add(new SqlToken(SqlTokenKind.Word, ident.ToString().ToUpperInvariant()));
                continue;
            }

            if (ch == '-' && i + 2 < sql.Length && sql[i + 1] == '>' && sql[i + 2] == '>')
            {
                tokens.Add(new SqlToken(SqlTokenKind.Operator, "->>"));
                i += 3;
                continue;
            }

            if ((ch == '-' && i + 1 < sql.Length && sql[i + 1] == '>') ||
                (ch == ':' && i + 1 < sql.Length && sql[i + 1] == ':') ||
                (ch == '<' && i + 1 < sql.Length && sql[i + 1] is '>' or '=') ||
                (ch == '!' && i + 1 < sql.Length && sql[i + 1] == '=') ||
                (ch == '>' && i + 1 < sql.Length && sql[i + 1] == '=') ||
                (ch == '|' && i + 1 < sql.Length && sql[i + 1] == '|'))
            {
                tokens.Add(new SqlToken(SqlTokenKind.Operator, sql[i..(i + 2)]));
                i += 2;
                continue;
            }

            switch (ch)
            {
                case '(':
                    tokens.Add(new SqlToken(SqlTokenKind.OpenParen, "("));
                    i++;
                    continue;
                case ')':
                    tokens.Add(new SqlToken(SqlTokenKind.CloseParen, ")"));
                    i++;
                    continue;
                case ',':
                    tokens.Add(new SqlToken(SqlTokenKind.Comma, ","));
                    i++;
                    continue;
                case '.':
                    tokens.Add(new SqlToken(SqlTokenKind.Dot, "."));
                    i++;
                    continue;
                case ';':
                    tokens.Add(new SqlToken(SqlTokenKind.Semicolon, ";"));
                    i++;
                    continue;
            }

            if (char.IsLetter(ch) || ch == '_')
            {
                var start = i++;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_' || sql[i] == '$'))
                    i++;
                tokens.Add(new SqlToken(SqlTokenKind.Word, sql[start..i].ToUpperInvariant()));
                continue;
            }

            if (char.IsDigit(ch))
            {
                var start = i++;
                while (i < sql.Length &&
                       (char.IsDigit(sql[i]) || (sql[i] == '.' && i + 1 < sql.Length && char.IsDigit(sql[i + 1]))))
                    i++;
                tokens.Add(new SqlToken(SqlTokenKind.Number, sql[start..i]));
                continue;
            }

            tokens.Add(new SqlToken(SqlTokenKind.Operator, ch.ToString()));
            i++;
        }
        return tokens;
    }

    private static void AppendCommaList(
        IReadOnlyList<SqlToken> tokens,
        int start,
        int end,
        List<SqlToken> output)
    {
        if (start > end) return;
        var depth = 0;
        var itemStart = start;
        for (var i = start; i <= end; i++)
        {
            var kind = tokens[i].Kind;
            if (kind == SqlTokenKind.OpenParen) depth++;
            else if (kind == SqlTokenKind.CloseParen) depth--;
            else if (kind == SqlTokenKind.Comma && depth == 0)
            {
                AppendNormalizedRange(tokens, itemStart, i - 1, unwrapOuter: true, output);
                output.Add(tokens[i]);
                itemStart = i + 1;
            }
        }
        AppendNormalizedRange(tokens, itemStart, end, unwrapOuter: true, output);
    }

    private static void AppendNormalizedRange(
        IReadOnlyList<SqlToken> tokens,
        int start,
        int end,
        bool unwrapOuter,
        List<SqlToken> output)
    {
        if (unwrapOuter)
        {
            while (start <= end &&
                   tokens[start].Kind == SqlTokenKind.OpenParen &&
                   FindMatchingParen(tokens, start, end) == end)
            {
                start++;
                end--;
            }
        }

        for (var i = start; i <= end; i++)
        {
            if (tokens[i].Kind != SqlTokenKind.OpenParen)
            {
                output.Add(tokens[i]);
                continue;
            }

            var close = FindMatchingParen(tokens, i, end);
            if (close < 0)
            {
                output.Add(tokens[i]);
                continue;
            }

            var prevWord = i > start && tokens[i - 1].Kind == SqlTokenKind.Word
                ? tokens[i - 1].Value
                : null;

            if (prevWord is "CAST" or "TRY_CAST")
            {
                var asIdx = FindWordInRange(tokens, i + 1, close - 1, "AS", topLevelOnly: true);
                if (asIdx >= 0)
                {
                    output.Add(tokens[i]);
                    AppendNormalizedRange(tokens, i + 1, asIdx - 1, unwrapOuter: true, output);
                    output.Add(tokens[asIdx]);
                    AppendNormalizedRange(tokens, asIdx + 1, close - 1, unwrapOuter: false, output);
                    output.Add(tokens[close]);
                    i = close;
                    continue;
                }
            }

            output.Add(tokens[i]);
            if (prevWord is not null && !NonFunctionWords.Contains(prevWord))
                AppendCommaList(tokens, i + 1, close - 1, output);
            else
                AppendNormalizedRange(tokens, i + 1, close - 1, unwrapOuter: true, output);
            output.Add(tokens[close]);
            i = close;
        }
    }

    private static int FindFirstOpenParen(IReadOnlyList<SqlToken> tokens)
    {
        for (var i = 0; i < tokens.Count; i++)
            if (tokens[i].Kind == SqlTokenKind.OpenParen)
                return i;
        return -1;
    }

    private static int FindMatchingParen(IReadOnlyList<SqlToken> tokens, int openIndex, int maxEnd)
    {
        var depth = 0;
        for (var i = openIndex; i <= maxEnd; i++)
        {
            if (tokens[i].Kind == SqlTokenKind.OpenParen) depth++;
            else if (tokens[i].Kind == SqlTokenKind.CloseParen && --depth == 0) return i;
        }
        return -1;
    }

    private static int FindWordInRange(
        IReadOnlyList<SqlToken> tokens,
        int start,
        int end,
        string word,
        bool topLevelOnly = false)
    {
        var depth = 0;
        for (var i = start; i <= end; i++)
        {
            var token = tokens[i];
            if (token.Kind == SqlTokenKind.OpenParen) depth++;
            else if (token.Kind == SqlTokenKind.CloseParen) depth--;
            else if ((!topLevelOnly || depth == 0) && IsWord(token, word)) return i;
        }
        return -1;
    }

    private static bool IsWord(SqlToken token, string word) =>
        token.Kind == SqlTokenKind.Word && string.Equals(token.Value, word, StringComparison.Ordinal);

    private static string FormatCanonical(IReadOnlyList<SqlToken> tokens)
    {
        var sb = new StringBuilder();
        foreach (var token in tokens)
        {
            if (token.Kind == SqlTokenKind.Word)
            {
                sb.Append('«');
                sb.Append(token.Value.Contains('»', StringComparison.Ordinal)
                    ? token.Value.Replace("»", "»»", StringComparison.Ordinal)
                    : token.Value);
                sb.Append('»');
            }
            else
            {
                sb.Append(token.Value);
            }
        }
        return sb.ToString();
    }
}

/// <summary>Thread-safe counters observing index DDL actions across <see cref="DuckDbDdlExecutor"/> lifetimes.</summary>
internal sealed class DuckDbIndexMetrics
{
    private int _created;
    private int _rebuilt;

    internal int Created => Volatile.Read(ref _created);
    internal int Rebuilt => Volatile.Read(ref _rebuilt);

    internal void RecordCreation() => Interlocked.Increment(ref _created);
    internal void RecordRebuild() => Interlocked.Increment(ref _rebuilt);
}
