using System.Buffers.Binary;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace Koan.Data.Relational.Npgsql.Runtime;

/// <summary>
/// Advisory transaction-scoped lock helper implementing PostgreSQL's <see cref="IRelationalHoldLock"/> (Rel §2, §4).
/// CockroachDB omits this helper because it uses optimistic serializable transactions instead of advisory locks.
/// </summary>
public static class NpgsqlAdvisoryLock
{
    /// <summary>Acquires PostgreSQL's transaction-scoped advisory lock bounded by <paramref name="timeout"/>.</summary>
    public static async ValueTask Acquire(
        DbConnection connection,
        string unitKey,
        TimeSpan timeout,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var lockTimeoutMs = Math.Max(1, (int)Math.Ceiling(timeout.TotalMilliseconds));
        await using var command = ((NpgsqlConnection)connection).CreateCommand();
        command.CommandTimeout = Math.Max(30, (int)Math.Ceiling(timeout.TotalSeconds) + 5);
        command.CommandText = $"SET LOCAL lock_timeout = '{lockTimeoutMs}ms'; SELECT pg_advisory_xact_lock(@lockKey)";
        command.Parameters.AddWithValue("lockKey", KeyOf(unitKey));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Deterministic 64-bit advisory lock key for <paramref name="unitKey"/>.</summary>
    public static long KeyOf(string unitKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(unitKey));
        return BinaryPrimitives.ReadInt64LittleEndian(hash);
    }
}
