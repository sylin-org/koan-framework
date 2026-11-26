using System.Data;
using System.Data.Common;
using System.Globalization;

namespace Koan.Data.Relational.Ado;

/// <summary>
/// Raw-ADO.NET command helpers shared by AOT-targeted relational adapters. Deliberately Dapper-free: Dapper's
/// <c>GetTypeDeserializerImpl</c> emits IL at runtime, which NativeAOT forbids.
/// </summary>
/// <remarks>
/// Helpers accept <see cref="IDbConnection"/> and obtain async ADO by casting the created command to
/// <see cref="DbCommand"/>. The connection is expected to be open; the command is disposed but the connection is not.
/// </remarks>
public static class AdoCommands
{
    /// <summary>Reads the canonical entity rows: <c>SELECT Id, Json …</c>.</summary>
    public static async Task<List<(string Id, string Json)>> QueryIdJsonAsync(
        IDbConnection conn, string sql, SqlParameters? parameters, IDbTransaction? tx, CancellationToken ct)
    {
        using var cmd = CreateCommand(conn, sql, parameters, tx, "@", stripParameterSigil: false, normalizeValue: null);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var rows = new List<(string Id, string Json)>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var id = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
            var json = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
            rows.Add((id, json));
        }
        return rows;
    }

    /// <summary>Executes a non-query (INSERT/UPDATE/DELETE/DDL) and returns the affected row count.</summary>
    public static async Task<int> ExecuteAsync(
        IDbConnection conn,
        string sql,
        SqlParameters? parameters,
        IDbTransaction? tx,
        CancellationToken ct,
        string parameterPrefix = "@",
        bool stripParameterSigil = false,
        Func<object?, object?>? normalizeValue = null)
    {
        using var cmd = CreateCommand(conn, sql, parameters, tx, parameterPrefix, stripParameterSigil, normalizeValue);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Executes a scalar query; <see cref="DBNull"/> is normalised to <c>null</c>.</summary>
    public static async Task<object?> ExecuteScalarAsync(
        IDbConnection conn,
        string sql,
        SqlParameters? parameters,
        IDbTransaction? tx,
        CancellationToken ct,
        string parameterPrefix = "@",
        bool stripParameterSigil = false,
        Func<object?, object?>? normalizeValue = null)
    {
        using var cmd = CreateCommand(conn, sql, parameters, tx, parameterPrefix, stripParameterSigil, normalizeValue);
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is DBNull ? null : result;
    }

    /// <summary>Executes a scalar query and coerces the result to <see cref="long"/> (0 when null).</summary>
    public static async Task<long> ExecuteScalarInt64Async(
        IDbConnection conn,
        string sql,
        SqlParameters? parameters,
        IDbTransaction? tx,
        CancellationToken ct,
        string parameterPrefix = "@",
        bool stripParameterSigil = false,
        Func<object?, object?>? normalizeValue = null)
    {
        var value = await ExecuteScalarAsync(
            conn, sql, parameters, tx, ct, parameterPrefix, stripParameterSigil, normalizeValue).ConfigureAwait(false);
        return value is null ? 0L : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Reads arbitrary rows as case-insensitive column→value dictionaries (the raw-SQL escape hatch): every row, or at most
    /// <paramref name="maxRows"/>. Rows past the bound are never materialized. With <paramref name="cancelAtBound"/> —
    /// which only a declared Read outside a caller's transaction may ask for — the command is also cancelled at the bound,
    /// so a driver that drains on close (Npgsql, SqlClient) does not read the rest; otherwise the reader drains to the end
    /// and every statement the command holds completes (DATA-0162, <see cref="Koan.Data.Core.Direct.BoundedReads"/>).
    /// </summary>
    public static Task<List<IReadOnlyDictionary<string, object?>>> QueryRowsAsync(
        IDbConnection conn,
        string sql,
        SqlParameters? parameters,
        IDbTransaction? tx,
        CancellationToken ct,
        int? maxRows = null,
        bool cancelAtBound = false,
        string parameterPrefix = "@",
        bool stripParameterSigil = false,
        Func<object?, object?>? normalizeValue = null)
        => QueryEntitiesAsync(
            conn,
            sql,
            parameters,
            tx,
            ReadRowDictionary,
            ct,
            maxRows,
            cancelAtBound,
            parameterPrefix,
            stripParameterSigil,
            normalizeValue);

    /// <summary>
    /// Reads entities through <paramref name="hydrate"/> using the shared bounded-read and parameter-binding pipeline.
    /// </summary>
    public static async Task<List<TEntity>> QueryEntitiesAsync<TEntity>(
        IDbConnection conn,
        string sql,
        SqlParameters? parameters,
        IDbTransaction? tx,
        Func<DbDataReader, TEntity> hydrate,
        CancellationToken ct,
        int? maxRows = null,
        bool cancelAtBound = false,
        string parameterPrefix = "@",
        bool stripParameterSigil = false,
        Func<object?, object?>? normalizeValue = null)
    {
        ArgumentNullException.ThrowIfNull(hydrate);
        using var cmd = CreateCommand(conn, sql, parameters, tx, parameterPrefix, stripParameterSigil, normalizeValue);
        var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var rows = new List<TEntity>();
        var bounded = false;
        try
        {
            while (true)
            {
                if (maxRows is { } limit && rows.Count >= limit)
                {
                    bounded = true;
                    break;
                }
                if (!await reader.ReadAsync(ct).ConfigureAwait(false)) break;
                rows.Add(hydrate(reader));
            }
        }
        catch
        {
            await reader.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        await Koan.Data.Core.Direct.BoundedReads.Close(cmd, reader, bounded && cancelAtBound, ct).ConfigureAwait(false);
        return rows;
    }

    private static IReadOnlyDictionary<string, object?> ReadRowDictionary(DbDataReader reader)
    {
        var dict = new Dictionary<string, object?>(reader.FieldCount, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            dict[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
        }
        return dict;
    }

    private static DbCommand CreateCommand(
        IDbConnection conn,
        string sql,
        SqlParameters? parameters,
        IDbTransaction? tx,
        string parameterPrefix,
        bool stripParameterSigil,
        Func<object?, object?>? normalizeValue)
    {
        var cmd = (DbCommand)conn.CreateCommand();
        if (tx is not null) cmd.Transaction = (DbTransaction)tx;
        cmd.CommandText = parameters is null
            ? sql
            : parameters.Bind(cmd, sql, parameterPrefix, stripParameterSigil, normalizeValue);
        return cmd;
    }
}
