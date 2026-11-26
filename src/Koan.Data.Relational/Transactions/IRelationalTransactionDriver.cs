using System.Data.Common;

namespace Koan.Data.Relational.Transactions;

/// <summary>
/// Store-specific connection, transaction, and lock mechanics delegated by <see cref="RelationalTransactionHub"/>.
/// </summary>
public interface IRelationalTransactionDriver
{
    /// <summary>Maximum duration a held transaction or serialized operation waits before timing out.</summary>
    TimeSpan HoldWaitTimeout { get; }

    /// <summary>
    /// Canonical store identity key for <paramref name="connectionString"/> and <paramref name="source"/> so two
    /// equivalent spellings share the same hold turn queue.
    /// </summary>
    string ResolveUnitKey(string connectionString, string source);

    /// <summary>Opens a dedicated (typically unpooled) connection for an atomic or held transaction unit.</summary>
    Task<DbConnection> OpenDedicatedConnection(string connectionString, string source, CancellationToken ct);

    /// <summary>Begins the native transaction for an atomic commit unit.</summary>
    Task<DbTransaction> BeginAtomicTransaction(DbConnection connection, CancellationToken ct);

    /// <summary>
    /// Begins the native transaction for a held transaction unit and optionally returns an async lock-release
    /// callback invoked when the unit ends.
    /// </summary>
    Task<(DbTransaction Transaction, Func<ValueTask>? ReleaseLock)> BeginHeldTransaction(
        DbConnection connection,
        string unitKey,
        TimeSpan waitTimeout,
        CancellationToken ct);

    /// <summary>Creates the provider-appropriate exception when waiting for a held transaction turn times out.</summary>
    Exception CreateHoldTimeoutException(TimeSpan waitTimeout);
}
