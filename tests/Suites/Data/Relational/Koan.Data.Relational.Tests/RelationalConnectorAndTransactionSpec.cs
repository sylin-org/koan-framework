using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using AwesomeAssertions;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Transactions;
using Xunit;

namespace Koan.Data.Relational.Tests;

public sealed class RelationalConnectorAndTransactionSpec
{
    private const int TransientErrNo = 40001;

    [Fact]
    public async Task TransactionManager_retries_transient_begin_lock_and_commit_using_host_TimeProvider()
    {
        var clock = new RecordingClock();
        var connector = new ScriptedConnector
        {
            BeginTransactionFailuresRemaining = 2
        };
        var dialect = new LockAndReadOnlyDialect(TransientMap())
        {
            AcquireFailuresRemaining = 1
        };
        var route = new RelationalRoute("Default", "fake://unit", "unit-retry");
        var retry = new RetrySchedule
        {
            FirstDelay = TimeSpan.FromMilliseconds(15),
            MaxDelay = TimeSpan.FromMilliseconds(60),
            MaxAttempts = 4
        };

        await using var manager = new RelationalTransactionManager(clock, retry);

        // Held begin retries 2 BeginTransaction transient failures (attempts 1-2) and 1 Acquire transient failure
        // (attempt 3 runs BeginTransaction then Acquire fails, attempt 4 succeeds both) -> 4 BeginAttempts & 3 retry ticks;
        // Commit then retries 1 Commit transient failure -> 4 retry ticks total.
        await using (var held = await manager.BeginHeld(
                         route,
                         connector,
                         dialect,
                         TimeSpan.FromSeconds(5),
                         TestContext.Current.CancellationToken))
        {
            connector.BeginAttempts.Should().Be(4);
            dialect.AcquireAttempts.Should().Be(2);
            clock.RecordedDelays.Should().HaveCount(3);

            connector.CommitFailuresRemaining = 1;
            await held.Commit(TestContext.Current.CancellationToken);
        }

        connector.CommitAttempts.Should().Be(2);
        dialect.ReleaseCalls.Should().Be(1);
        clock.RecordedDelays.Should().HaveCount(4);
        clock.RecordedDelays.Should().AllSatisfy(delay => delay.Should().BeGreaterThan(TimeSpan.Zero));
    }

    [Fact]
    public async Task TransactionManager_never_retries_transient_failures_inside_the_unit_body()
    {
        var clock = new RecordingClock();
        var connector = new ScriptedConnector();
        var dialect = new LockAndReadOnlyDialect(TransientMap());
        var route = new RelationalRoute("Default", "fake://unit", "unit-body-throw");
        var retry = new RetrySchedule
        {
            FirstDelay = TimeSpan.FromMilliseconds(10),
            MaxDelay = TimeSpan.FromMilliseconds(40),
            MaxAttempts = 4
        };

        await using var manager = new RelationalTransactionManager(clock, retry);

        var bodyCalls = 0;
        await FluentActions.Invoking(async () =>
        {
            await using var scope = await manager.BeginAtomic(route, connector, dialect, TestContext.Current.CancellationToken);
            bodyCalls++;
            throw new TransientDbException();
        }).Should().ThrowAsync<TransientDbException>();

        bodyCalls.Should().Be(1);
        connector.BeginAttempts.Should().Be(1);
        clock.RecordedDelays.Should().BeEmpty();
    }

    [Fact]
    public async Task ReadOnlySession_uses_Dedicated_outside_unit_and_toggles_ReadOnly_on_held_unit()
    {
        var clock = new RecordingClock();
        var connector = new ScriptedConnector();
        var dialect = new LockAndReadOnlyDialect(TransientMap(), requireReadOnlyTransaction: true);
        var route = new RelationalRoute("Default", "fake://ro", "unit-ro");

        await using var manager = new RelationalTransactionManager(clock);

        // Outside a held unit: opens ConnectionUse.Dedicated, optionally begins a read-only transaction, runs ReadOnlyBegin.
        await using (var outside = await RelationalReadOnlySession.Open(
                         route,
                         connector,
                         dialect,
                         manager,
                         static v => v,
                         TestContext.Current.CancellationToken))
        {
            connector.OpenUses.Should().Equal(ConnectionUse.Dedicated);
            connector.LastConnection!.Commands.Should().Equal("SET READ ONLY");
            outside.Transaction.Should().NotBeNull();
        }

        // Inside a held unit: reuses the held connection/tx, enters ReadOnlyBegin, and runs ReadOnlyEnd on dispose.
        await using var held = await manager.BeginHeld(
            route,
            connector,
            dialect,
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        var opensBeforeHeldRead = connector.OpenUses.Count;
        var unit = manager.CurrentUnit(route.UnitKey)!;
        var heldConnection = (ScriptedConnection)unit.Connection;

        await using (var inside = await RelationalReadOnlySession.Open(
                         route,
                         connector,
                         dialect,
                         manager,
                         static v => v,
                         TestContext.Current.CancellationToken))
        {
            connector.OpenUses.Count.Should().Be(opensBeforeHeldRead, "held unit reuses its active connection");
            inside.Connection.Should().BeSameAs(heldConnection);
            heldConnection.Commands.Should().Equal("SET READ ONLY");
        }

        heldConnection.Commands.Should().Equal("SET READ ONLY", "SET READ WRITE");
    }

    [Fact]
    public async Task RelationalProbe_checks_missing_local_files_without_creating_them_and_probes_existing_targets_readonly()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"koan-rel-probe-{Guid.CreateVersion7():n}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var connector = new ScriptedConnector();
            var dialect = new LockAndReadOnlyDialect(TransientMap());

            // 1. Missing file beneath an existing directory: Reachable without touching disk or opening connections.
            var missingPath = Path.Combine(tempRoot, "nested", "store.db");
            var missingRoute = new RelationalRoute(
                "Default",
                $"Data Source={missingPath}",
                "probe-missing",
                Local: LocalRoute.Of(missingPath, "store.db", tempRoot));
            var missingProbe = new RelationalProbe(connector, dialect, () => missingRoute);

            var missingResult = await missingProbe.Probe(missingRoute.Local!.ToString(), TestContext.Current.CancellationToken);
            missingResult.Reachable.Should().BeTrue();
            Directory.Exists(Path.GetDirectoryName(missingPath)).Should().BeFalse();
            File.Exists(missingPath).Should().BeFalse();
            connector.OpenUses.Should().BeEmpty();

            // 2. Path whose ancestor is a regular file: Unreachable.
            var anchorFile = Path.Combine(tempRoot, "anchor.txt");
            await File.WriteAllTextAsync(anchorFile, "anchor", TestContext.Current.CancellationToken);
            var blockedPath = Path.Combine(anchorFile, "child.db");
            var blockedRoute = new RelationalRoute(
                "Default",
                $"Data Source={blockedPath}",
                "probe-blocked",
                Local: LocalRoute.Of(blockedPath, "child.db", tempRoot));
            var blockedProbe = new RelationalProbe(connector, dialect, () => blockedRoute);

            var blockedResult = await blockedProbe.Probe(blockedRoute.Local!.ToString(), TestContext.Current.CancellationToken);
            blockedResult.Reachable.Should().BeFalse();
            blockedResult.Reason.Should().Be(AdapterReason.Unreachable);

            // 3. Existing local file: opens ConnectionUse.ReadOnly, executes probeSql + describeReached.
            var existingFile = Path.Combine(tempRoot, "live.db");
            await File.WriteAllTextAsync(existingFile, "live", TestContext.Current.CancellationToken);
            var existingRoute = new RelationalRoute(
                "Default",
                $"Data Source={existingFile}",
                "probe-live",
                Local: LocalRoute.Of(existingFile, "live.db", tempRoot));
            var liveProbe = new RelationalProbe(
                connector,
                dialect,
                () => existingRoute,
                probeSql: "SELECT 1",
                describeReached: (_, _) => ValueTask.FromResult<string?>("probe-described"));

            var liveResult = await liveProbe.Probe(existingRoute.Local!.ToString(), TestContext.Current.CancellationToken);
            liveResult.Reachable.Should().BeTrue();
            liveResult.Message.Should().Be("probe-described");
            connector.OpenUses.Should().Equal(ConnectionUse.ReadOnly);
            connector.LastConnection!.Commands.Should().Contain("SELECT 1");

            // 4. Failure redacts credentials when driver open/probe fails.
            var failingConnector = new ScriptedConnector
            {
                FailOpenWith = new ArgumentException("Server=db;Password=super-secret-value; is invalid")
            };
            var serverRoute = new RelationalRoute("Default", "Server=db;Password=super-secret-value;", "probe-server");
            var failProbe = new RelationalProbe(failingConnector, dialect, () => serverRoute);

            var failResult = await failProbe.Probe("Server=db", TestContext.Current.CancellationToken);
            failResult.Reachable.Should().BeFalse();
            failResult.Reason.Should().Be(AdapterReason.Misconfigured);
            failResult.Message.Should().NotContain("super-secret-value");
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static FailureMap TransientMap() => new FailureMap(
            (TransientErrNo.ToString(), new FailureMeaning(AdapterFailureKind.Transient)))
        .For<TransientDbException>(_ => [TransientErrNo.ToString()],
            (TransientErrNo.ToString(), new FailureMeaning(AdapterFailureKind.Transient)));

    private sealed class TransientDbException() : DbException("transient failure");

    private sealed class RecordingClock : TimeProvider
    {
        public List<TimeSpan> RecordedDelays { get; } = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != Timeout.InfiniteTimeSpan && dueTime > TimeSpan.Zero)
                RecordedDelays.Add(dueTime);
            // Fire asynchronously on a worker tick so Task.Delay observes an active retry without waiting in wall time.
            _ = Task.Run(() => callback(state));
            return new NoopTimer();
        }

        private sealed class NoopTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => false;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class LockAndReadOnlyDialect(FailureMap failures, bool requireReadOnlyTransaction = false)
        : TestJsonRelationalDialect("test-rl7", new StoreProfile(failures: failures)), IRelationalDialect, IRelationalHoldLock
    {
        public int AcquireAttempts { get; private set; }
        public int AcquireFailuresRemaining { get; set; }
        public int ReleaseCalls { get; private set; }

        string IRelationalDialect.ReadOnlyBegin => "SET READ ONLY";
        string? IRelationalDialect.ReadOnlyEnd => "SET READ WRITE";
        bool IRelationalDialect.ReadOnlyRequiresTransaction => requireReadOnlyTransaction;

        public ValueTask Acquire(DbConnection connection, string unitKey, TimeSpan timeout, CancellationToken ct = default)
        {
            AcquireAttempts++;
            if (AcquireFailuresRemaining > 0)
            {
                AcquireFailuresRemaining--;
                return ValueTask.FromException(new TransientDbException());
            }
            return ValueTask.CompletedTask;
        }

        public ValueTask Release(DbConnection connection, string unitKey, CancellationToken ct = default)
        {
            ReleaseCalls++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ScriptedConnector : IRelationalConnector
    {
        public List<ConnectionUse> OpenUses { get; } = [];
        public ScriptedConnection? LastConnection { get; private set; }
        public int BeginAttempts { get; private set; }
        public int BeginTransactionFailuresRemaining { get; set; }
        public int CommitAttempts { get; private set; }
        public int CommitFailuresRemaining { get; set; }
        public Exception? FailOpenWith { get; set; }

        public ValueTask<DbConnection> Open(RelationalRoute route, ConnectionUse use, CancellationToken ct = default)
        {
            if (FailOpenWith is not null) return ValueTask.FromException<DbConnection>(FailOpenWith);
            OpenUses.Add(use);
            var conn = new ScriptedConnection(this);
            LastConnection = conn;
            return ValueTask.FromResult<DbConnection>(conn);
        }

        public void OnOpen(RelationalRoute route, Func<DbConnection, CancellationToken, ValueTask> initializer) { }

        public ValueTask<DbTransaction> BeginTransaction(DbConnection connection, bool immediate, CancellationToken ct = default)
        {
            BeginAttempts++;
            if (BeginTransactionFailuresRemaining > 0)
            {
                BeginTransactionFailuresRemaining--;
                return ValueTask.FromException<DbTransaction>(new TransientDbException());
            }
            return ValueTask.FromResult<DbTransaction>(new ScriptedTransaction((ScriptedConnection)connection, this));
        }

        internal void CommitAttempt()
        {
            CommitAttempts++;
            if (CommitFailuresRemaining > 0)
            {
                CommitFailuresRemaining--;
                throw new TransientDbException();
            }
        }
    }

    private sealed class ScriptedConnection(ScriptedConnector owner) : DbConnection
    {
        public List<string> Commands { get; } = [];
        [AllowNull] public override string ConnectionString { get; set; } = "";
        public override string Database => "scripted";
        public override string DataSource => "scripted";
        public override string ServerVersion => "1.0";
        public override ConnectionState State => ConnectionState.Open;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() { }
        public override void Open() { }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) =>
            new ScriptedTransaction(this, owner);
        protected override DbCommand CreateDbCommand() => new ScriptedCommand(this);
    }

    private sealed class ScriptedTransaction(ScriptedConnection connection, ScriptedConnector owner) : DbTransaction
    {
        public override IsolationLevel IsolationLevel => IsolationLevel.Serializable;
        protected override DbConnection? DbConnection => connection;
        public override void Commit() => owner.CommitAttempt();
        public override void Rollback() { }
    }

    private sealed class ScriptedCommand(ScriptedConnection connection) : DbCommand
    {
        private readonly EmptyParams _params = new();
        [AllowNull] public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = connection;
        protected override DbParameterCollection DbParameterCollection => _params;
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() { }
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new EmptyParam();

        public override int ExecuteNonQuery()
        {
            connection.Commands.Add(CommandText);
            return 0;
        }

        public override object? ExecuteScalar()
        {
            connection.Commands.Add(CommandText);
            return 1L;
        }

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw new NotSupportedException();
    }

    private sealed class EmptyParam : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; }
        public override bool IsNullable { get; set; }
        [AllowNull] public override string ParameterName { get; set; } = "";
        [AllowNull] public override string SourceColumn { get; set; } = "";
        public override object? Value { get; set; }
        public override bool SourceColumnNullMapping { get; set; }
        public override int Size { get; set; }
        public override void ResetDbType() { }
    }

    private sealed class EmptyParams : DbParameterCollection
    {
        public override int Count => 0;
        public override object SyncRoot => this;
        public override int Add(object value) => 0;
        public override void AddRange(Array values) { }
        public override void Clear() { }
        public override bool Contains(object value) => false;
        public override bool Contains(string value) => false;
        public override void CopyTo(Array array, int index) { }
        public override IEnumerator GetEnumerator() => Array.Empty<object>().GetEnumerator();
        public override int IndexOf(object value) => -1;
        public override int IndexOf(string parameterName) => -1;
        public override void Insert(int index, object value) { }
        public override void Remove(object value) { }
        public override void RemoveAt(int index) { }
        public override void RemoveAt(string parameterName) { }
        protected override DbParameter GetParameter(int index) => throw new IndexOutOfRangeException();
        protected override DbParameter GetParameter(string parameterName) => throw new IndexOutOfRangeException();
        protected override void SetParameter(int index, DbParameter value) { }
        protected override void SetParameter(string parameterName, DbParameter value) { }
    }
}
