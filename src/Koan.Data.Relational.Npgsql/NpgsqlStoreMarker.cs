using Koan.Data.Relational.Orchestration;
using Npgsql;

namespace Koan.Data.Relational.Npgsql;

/// <summary>
/// The store marker of a PostgreSQL route (DATA-0148): one row of the shared <c>__koan_store</c> table in the schema
/// the route writes its tables to, so one database under two schemas holds two markers, as it holds two sets of tables.
/// </summary>
public static class NpgsqlStoreMarker
{
    public static async ValueTask<string?> Read(
        string connection,
        string schema,
        IRelationalDialect dialect,
        IRelationalDdl ddl,
        bool create,
        CancellationToken ct = default)
    {
        await using var session = new NpgsqlConnection(connection);
        await session.OpenAsync(ct).ConfigureAwait(false);
        return await RelationalStampStore.ReadStoreMarker(
            session, transaction: null, dialect, ddl, schema, create, ct).ConfigureAwait(false);
    }
}
