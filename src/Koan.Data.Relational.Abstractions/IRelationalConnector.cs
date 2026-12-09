using System.Data.Common;
using Koan.Core.Routes;
using Koan.Data.Abstractions.Sources;

namespace Koan.Data.Relational;

/// <summary>Intent for opening a relational connection through <see cref="IRelationalConnector"/>.</summary>
public enum ConnectionUse
{
    /// <summary>A normal pooled connection shared with the connector's route.</summary>
    Shared = 0,

    /// <summary>A dedicated connection from a pool apart from the shared one (transactions, read-only session isolation, provisioning).</summary>
    Dedicated = 1,

    /// <summary>A read-only non-creating connection used for probes, catalog inspection, and external read lanes.</summary>
    ReadOnly = 2
}

/// <summary>
/// Resolved relational route target passed to <see cref="IRelationalConnector"/> and
/// <c>RelationalTransactionManager</c>.
/// </summary>
public sealed record RelationalRoute(
    string Source,
    string ConnectionString,
    string UnitKey,
    DataSourceAccess Access = DataSourceAccess.ReadWrite,
    StorageLifecycle StorageLifecycle = StorageLifecycle.Managed,
    LocalRoute? Local = null)
{
    /// <summary>Whether database headers and journal modes must remain untouched (External or ReadOnly sources).</summary>
    public bool PreserveHeader => StorageLifecycle == StorageLifecycle.External || Access == DataSourceAccess.ReadOnly;
}

/// <summary>
/// Connection owner published by a relational driver/connector (Rel §2, §5): holds normalized per-route state,
/// opens shared/dedicated/read-only connections, and runs <see cref="OnOpen"/> initializers (for paired vector stores
/// such as SqliteVec / PgVector).
/// </summary>
public interface IRelationalConnector
{
    /// <summary>Opens a connection to <paramref name="route"/> with its posture and <see cref="OnOpen"/> hooks applied.</summary>
    ValueTask<DbConnection> Open(RelationalRoute route, ConnectionUse use, CancellationToken ct = default);

    /// <summary>Registers a per-connection initializer run whenever <paramref name="route"/> opens a connection.</summary>
    void OnOpen(RelationalRoute route, Func<DbConnection, CancellationToken, ValueTask> initializer);

    /// <summary>Begins a local or unit transaction on an already opened connection.</summary>
    ValueTask<DbTransaction> BeginTransaction(DbConnection connection, bool immediate, CancellationToken ct = default)
        => connection.BeginTransactionAsync(ct);

    /// <summary>Begins a read-only transaction for <see cref="ConnectionUse.ReadOnly"/> / session isolation.</summary>
    ValueTask<DbTransaction> BeginReadOnlyTransaction(DbConnection connection, CancellationToken ct = default)
        => BeginTransaction(connection, immediate: false, ct);
}
