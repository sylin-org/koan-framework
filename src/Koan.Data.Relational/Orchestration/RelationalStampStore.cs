using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Koan.Core.Naming;
using Koan.Data.Abstractions;
using Koan.Data.Relational.Ado;

namespace Koan.Data.Relational.Orchestration;

/// <summary>
/// Owns the shared <c>__koan_store</c> stamp and store-marker table across every relational store (Rel §3, data §12.4).
/// Stores both the store identity marker (<see cref="StoreMarkerSlot"/>) and one fingerprint stamp per managed index
/// or lexical structure so drift detection requires no store-specific SQL AST parsing.
/// </summary>
public static class RelationalStampStore
{
    public const string StoreMarkerSlot = "store";
    private const string SlotColumn = "slot";
    private const string ValueColumn = "id";

    public static RelationalTableDefinition Table(string schema) => new(
        schema,
        StoreMarker.Name,
        [
            new RelationalColumnDefinition(SlotColumn, typeof(string), IsIdentity: true),
            new RelationalColumnDefinition(ValueColumn, typeof(string))
        ],
        [SlotColumn]);

    public static string IndexSlot(RelationalTableDefinition table, string indexName) =>
        $"idx:{IdentifierComposer.Hash($"{table.Schema}\0{table.Name}\0{indexName}", 32)}";

    public static string LexicalSlot(RelationalTableDefinition table, string lexicalName) =>
        $"lex:{IdentifierComposer.Hash($"{table.Schema}\0{table.Name}\0{lexicalName}", 32)}";

    public static string StampFor(
        IRelationalDialect dialect,
        RelationalTableDefinition table,
        RelationalIndexDefinition index)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(index);

        var sb = new StringBuilder();
        sb.Append(dialect.ProviderName).Append('\n')
          .Append(table.Schema).Append('\n')
          .Append(table.Name).Append('\n')
          .Append(index.Name).Append('\n')
          .Append(index.Unique ? '1' : '0').Append('\n');
        foreach (var part in index.Parts)
            sb.Append(part.Path).Append('|').Append(part.PhysicalType.FullName).Append('|').Append(part.EncodingId).Append('\n');
        if (dialect is IRelationalDdl ddl)
            sb.Append(ddl.CreateIndex(table, index).Text).Append('\n');

        return $"v1:{Hash(sb.ToString())}";
    }

    public static string StampForLexical(
        IRelationalDialect dialect,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(lexical);

        var sb = new StringBuilder();
        sb.Append(dialect.ProviderName).Append('\n')
          .Append(table.Schema).Append('\n')
          .Append(table.Name).Append('\n')
          .Append(lexical.Name).Append('\n')
          .Append(lexical.Language).Append('\n');
        foreach (var part in lexical.Parts)
        {
            sb.Append(part.Path).Append('|')
              .Append(part.PhysicalType.FullName).Append('|')
              .Append(dialect.ReadPath(part.Path, MappingValueShape.Scalar, part.PhysicalType))
              .Append('\n');
        }

        return $"v1:{Hash(sb.ToString())}";
    }

    public static async Task<IReadOnlyDictionary<string, string>> ReadStamps(
        DbConnection connection,
        DbTransaction? transaction,
        IRelationalDialect dialect,
        IRelationalDdl ddl,
        string schema,
        IReadOnlyList<string> slots,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(ddl);
        ArgumentNullException.ThrowIfNull(slots);

        if (slots.Count == 0) return new Dictionary<string, string>(StringComparer.Ordinal);

        var stampTable = Table(schema);
        var shape = await ddl.Describe(connection, stampTable, transaction, ct).ConfigureAwait(false);
        if (shape is null) return new Dictionary<string, string>(StringComparer.Ordinal);
        if (IsLegacyIntegerSlot(shape)) return new Dictionary<string, string>(StringComparer.Ordinal);

        var slotCol = dialect.QuoteIdent(SlotColumn);
        var idCol = dialect.QuoteIdent(ValueColumn);
        var qualified = ddl.QualifyTable(stampTable);

        var placeholders = new string[slots.Count];
        var values = new object?[slots.Count];
        for (var i = 0; i < slots.Count; i++)
        {
            placeholders[i] = dialect.Parameter(i);
            values[i] = slots[i];
        }

        var sql = $"SELECT {slotCol}, {idCol} FROM {qualified} WHERE {slotCol} IN ({string.Join(", ", placeholders)})";
        var rows = await AdoCommands.QueryEntities(
            connection,
            sql,
            SqlParameters.Positional(values),
            transaction,
            static reader => (Slot: reader.GetString(0), Stamp: reader.IsDBNull(1) ? string.Empty : reader.GetString(1)),
            ct,
            maxRows: null,
            cancelAtBound: false,
            dialect.ParameterPrefix(),
            dialect.StripParameterSigil,
            null).ConfigureAwait(false);

        var result = new Dictionary<string, string>(rows.Count, StringComparer.Ordinal);
        foreach (var row in rows)
            result[row.Slot] = row.Stamp;
        return result;
    }

    public static async Task WriteStamp(
        DbConnection connection,
        DbTransaction? transaction,
        IRelationalDialect dialect,
        IRelationalDdl ddl,
        string schema,
        string slot,
        string stamp,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(ddl);
        ArgumentException.ThrowIfNullOrWhiteSpace(slot);
        ArgumentNullException.ThrowIfNull(stamp);

        var stampTable = Table(schema);
        var shape = await EnsureTable(connection, transaction, dialect, ddl, stampTable, ct).ConfigureAwait(false);
        if (IsLegacyIntegerSlot(shape)) return;

        var slotCol = dialect.QuoteIdent(SlotColumn);
        var idCol = dialect.QuoteIdent(ValueColumn);
        var qualified = ddl.QualifyTable(stampTable);

        var existing = await AdoCommands.ExecuteScalar(
            connection,
            $"SELECT {idCol} FROM {qualified} WHERE {slotCol} = {dialect.Parameter(0)}",
            SqlParameters.Positional([slot]),
            transaction,
            ct,
            dialect.ParameterPrefix(),
            dialect.StripParameterSigil).ConfigureAwait(false) as string;

        if (string.Equals(existing, stamp, StringComparison.Ordinal)) return;

        var updateSql = $"UPDATE {qualified} SET {idCol} = {dialect.Parameter(0)} WHERE {slotCol} = {dialect.Parameter(1)}";
        if (existing is not null)
        {
            await AdoCommands.Execute(
                connection,
                updateSql,
                SqlParameters.Positional([stamp, slot]),
                transaction,
                ct,
                dialect.ParameterPrefix(),
                dialect.StripParameterSigil).ConfigureAwait(false);
            return;
        }

        var insertSql = $"INSERT INTO {qualified} ({slotCol}, {idCol}) VALUES ({dialect.Parameter(0)}, {dialect.Parameter(1)})";
        try
        {
            await AdoCommands.Execute(
                connection,
                insertSql,
                SqlParameters.Positional([slot, stamp]),
                transaction,
                ct,
                dialect.ParameterPrefix(),
                dialect.StripParameterSigil).ConfigureAwait(false);
        }
        catch (DbException) when (transaction is null)
        {
            // Another replica inserted the slot concurrently.
            await AdoCommands.Execute(
                connection,
                updateSql,
                SqlParameters.Positional([stamp, slot]),
                tx: null,
                ct,
                dialect.ParameterPrefix(),
                dialect.StripParameterSigil).ConfigureAwait(false);
        }
    }

    public static async ValueTask<string?> ReadStoreMarker(
        DbConnection connection,
        DbTransaction? transaction,
        IRelationalDialect dialect,
        IRelationalDdl ddl,
        string schema,
        bool create,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(ddl);

        var stampTable = Table(schema);
        var shape = await ddl.Describe(connection, stampTable, transaction, ct).ConfigureAwait(false);
        if (shape is null)
        {
            if (!create) return null;
            shape = await EnsureTable(connection, transaction, dialect, ddl, stampTable, ct).ConfigureAwait(false);
        }

        var legacyInt = IsLegacyIntegerSlot(shape);
        object slotKey = legacyInt ? 1 : StoreMarkerSlot;
        var slotCol = dialect.QuoteIdent(SlotColumn);
        var idCol = dialect.QuoteIdent(ValueColumn);
        var qualified = ddl.QualifyTable(stampTable);

        var readSql = $"SELECT {idCol} FROM {qualified} WHERE {slotCol} = {dialect.Parameter(0)}";
        var existing = await AdoCommands.ExecuteScalar(
            connection,
            readSql,
            SqlParameters.Positional([slotKey]),
            transaction,
            ct,
            dialect.ParameterPrefix(),
            dialect.StripParameterSigil).ConfigureAwait(false) as string;
        if (existing is not null || !create) return existing;

        var insertSql = $"INSERT INTO {qualified} ({slotCol}, {idCol}) VALUES ({dialect.Parameter(0)}, {dialect.Parameter(1)})";
        try
        {
            await AdoCommands.Execute(
                connection,
                insertSql,
                SqlParameters.Positional([slotKey, StoreMarker.NewId()]),
                transaction,
                ct,
                dialect.ParameterPrefix(),
                dialect.StripParameterSigil).ConfigureAwait(false);
        }
        catch (DbException) when (transaction is null)
        {
            // Concurrent writer won the first marker insert.
        }

        return await AdoCommands.ExecuteScalar(
            connection,
            readSql,
            SqlParameters.Positional([slotKey]),
            transaction,
            ct,
            dialect.ParameterPrefix(),
            dialect.StripParameterSigil).ConfigureAwait(false) as string;
    }

    private static async Task<RelationalTableShape> EnsureTable(
        DbConnection connection,
        DbTransaction? transaction,
        IRelationalDialect dialect,
        IRelationalDdl ddl,
        RelationalTableDefinition stampTable,
        CancellationToken ct)
    {
        var shape = await ddl.Describe(connection, stampTable, transaction, ct).ConfigureAwait(false);
        if (shape is not null) return shape;

        try
        {
            foreach (var statement in ddl.CreateTable(stampTable))
            {
                await AdoCommands.Execute(
                    connection,
                    statement.Text,
                    parameters: null,
                    transaction,
                    ct,
                    dialect.ParameterPrefix(),
                    dialect.StripParameterSigil).ConfigureAwait(false);
            }
        }
        catch (DbException) when (transaction is null)
        {
            // Another replica created the table concurrently.
        }

        return await ddl.Describe(connection, stampTable, transaction, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Failed to ensure stamp table '{stampTable}'.");
    }

    private static bool IsLegacyIntegerSlot(RelationalTableShape shape) =>
        shape.Columns.TryGetValue(SlotColumn, out var col) && col?.Family == RelationalColumnFamily.Integer;

    private static string Hash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes, 0, 16).ToLowerInvariant();
    }
}
