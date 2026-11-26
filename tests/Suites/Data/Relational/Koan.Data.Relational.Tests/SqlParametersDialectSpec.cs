using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Transactions;
using Xunit;

namespace Koan.Data.Relational.Tests;

public sealed class SqlParametersDialectSpec
{
    private enum SampleState
    {
        Draft,
        Published
    }

    [Fact]
    public void Dollar_prefix_with_strip_sigil_binds_bare_names_and_expands_in_clause()
    {
        var parameters = new SqlParameters()
            .Add("$state", SampleState.Published)
            .Add("@ids", new[] { "a", "b", "c" });
        using var cmd = new FakeDbCommand();

        var sql = parameters.Bind(
            cmd,
            "SELECT * FROM t WHERE State = $state AND Id IN @ids",
            parameterPrefix: "$",
            stripSigilFromParameterName: true);

        sql.Should().Be("SELECT * FROM t WHERE State = $state AND Id IN ($ids__0, $ids__1, $ids__2)");
        cmd.Parameters.Count.Should().Be(4);
        cmd.Parameters[0].ParameterName.Should().Be("state");
        cmd.Parameters[0].Value.Should().Be(EnumStorageEncoding.Format(SampleState.Published));
        cmd.Parameters[1].ParameterName.Should().Be("ids__0");
        cmd.Parameters[1].Value.Should().Be("a");
        cmd.Parameters[2].ParameterName.Should().Be("ids__1");
        cmd.Parameters[2].Value.Should().Be("b");
        cmd.Parameters[3].ParameterName.Should().Be("ids__2");
        cmd.Parameters[3].Value.Should().Be("c");
    }

    [Fact]
    public void Empty_in_clause_rewrites_to_contradiction_with_custom_prefix()
    {
        var parameters = new SqlParameters().Add("$ids", Array.Empty<int>());
        using var cmd = new FakeDbCommand();

        var sql = parameters.Bind(
            cmd,
            "SELECT * FROM t WHERE Id IN $ids",
            parameterPrefix: "$",
            stripSigilFromParameterName: true);

        sql.Should().Be("SELECT * FROM t WHERE Id IN (SELECT NULL WHERE 1=0)");
        cmd.Parameters.Count.Should().Be(0);
    }

    [Fact]
    public void NormalizeValue_runs_before_ISqlParameterValue_including_in_list_elements()
    {
        var parameters = new SqlParameters()
            .Add("single", 10)
            .Add("list", new[] { 20, 30 });
        using var cmd = new FakeDbCommand();

        var sql = parameters.Bind(
            cmd,
            "SELECT * FROM t WHERE A = @single AND B IN @list",
            normalizeValue: static v => v is int n ? new TaggedValue(n * 2) : v);

        sql.Should().Be("SELECT * FROM t WHERE A = @single AND B IN (@list__0, @list__1)");
        cmd.Parameters["@single"].Value.Should().Be("tag:20");
        cmd.Parameters["@list__0"].Value.Should().Be("tag:40");
        cmd.Parameters["@list__1"].Value.Should().Be("tag:60");
    }

    [Fact]
    public async Task AdoCommands_supports_custom_parameter_prefix_and_QueryEntitiesAsync()
    {
        await using var conn = new FakeDbConnection(rows: [[1, "Alpha"], [2, "Beta"]]);
        await conn.OpenAsync();
        var parameters = new SqlParameters().Add("min", 1);

        var entities = await AdoCommands.QueryEntitiesAsync(
            conn,
            "SELECT Id, Name FROM Items WHERE Id >= $min",
            parameters,
            tx: null,
            reader => (Id: reader.GetInt32(0), Name: reader.GetString(1)),
            CancellationToken.None,
            maxRows: 1,
            cancelAtBound: true,
            parameterPrefix: "$",
            stripParameterSigil: true);

        entities.Should().Equal((1, "Alpha"));
        conn.LastCommand!.CommandText.Should().Be("SELECT Id, Name FROM Items WHERE Id >= $min");
        conn.LastCommand.Parameters[0].ParameterName.Should().Be("min");
        conn.LastCommand.Parameters[0].Value.Should().Be(1);
        conn.LastCommand.WasCancelled.Should().BeTrue();
    }

    [Fact]
    public async Task TransactionHub_atomic_unit_commits_without_rollback_and_rolls_back_uncommitted()
    {
        var driver = new FakeTransactionDriver(TimeSpan.FromMilliseconds(200));
        await using var hub = new RelationalTransactionHub(driver);

        var rolledBack = 0;
        await using (var scope = await hub.BeginAtomicUnit("fake://db", "main"))
        {
            var unit = hub.CurrentUnit("fake://db", "main");
            unit.Should().NotBeNull();
            unit!.OnRollback("tbl", () => rolledBack++);
            await scope.Commit(CancellationToken.None);
        }

        rolledBack.Should().Be(0);
        driver.Connections.Should().ContainSingle();
        driver.Connections[0].Transactions[0].Committed.Should().BeTrue();
        driver.Connections[0].Transactions[0].RolledBack.Should().BeFalse();
        hub.CurrentUnit("fake://db", "main").Should().BeNull();

        await using (await hub.BeginAtomicUnit("fake://db", "main"))
        {
            var unit = hub.CurrentUnit("fake://db", "main");
            unit!.OnRollback("tbl", () => rolledBack++);
            unit.OnRollback("tbl", () => rolledBack++); // idempotent per target
        }

        rolledBack.Should().Be(1);
        driver.Connections.Should().HaveCount(2);
        driver.Connections[1].Transactions[0].Committed.Should().BeFalse();
        driver.Connections[1].Transactions[0].RolledBack.Should().BeTrue();
    }

    [Fact]
    public async Task TransactionHub_held_units_queue_and_nested_hold_times_out()
    {
        var driver = new FakeTransactionDriver(TimeSpan.FromMilliseconds(120));
        await using var hub = new RelationalTransactionHub(driver);

        await using var first = await hub.BeginHeldUnit("fake://db", "main");
        var firstUnit = hub.CurrentUnit("fake://db", "main");
        firstUnit.Should().NotBeNull();

        // Nested hold in the same flow on the same key times out without losing outer CurrentUnit.
        var nested = async () => await hub.BeginHeldUnit("fake://db", "main");
        await nested.Should().ThrowAsync<TimeoutException>();
        hub.CurrentUnit("fake://db", "main").Should().BeSameAs(firstUnit);

        // Concurrent held unit waits until first disposes.
        var secondAcquired = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondTask = Task.Run(async () =>
        {
            await using var second = await hub.BeginHeldUnit("fake://db", "main");
            secondAcquired.SetResult(true);
            await second.Commit(CancellationToken.None);
        });

        await Task.Delay(30);
        secondAcquired.Task.IsCompleted.Should().BeFalse();

        await first.Commit(CancellationToken.None);
        await first.DisposeAsync();

        (await secondAcquired.Task.WaitAsync(TimeSpan.FromSeconds(2))).Should().BeTrue();
        await secondTask;
    }

    [Fact]
    public async Task TransactionHub_abort_and_host_disposal_roll_back_and_reject_later_turns()
    {
        var driver = new FakeTransactionDriver(TimeSpan.FromMilliseconds(200));
        var hub = new RelationalTransactionHub(driver);

        var rolledBack = 0;
        var held = await hub.BeginHeldUnit("fake://db", "main");
        var unit = hub.CurrentUnit("fake://db", "main")!;
        unit.OnRollback("t1", () => rolledBack++);

        await hub.DisposeAsync();

        held.EndedBecause.Should().Be("the host stopped");
        rolledBack.Should().Be(1);
        driver.Connections[0].Transactions[0].RolledBack.Should().BeTrue();

        var enterAfterAbort = async () => await unit.Enter(CancellationToken.None);
        await enterAfterAbort.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*the host stopped*");

        var commitAfterAbort = async () => await held.Commit(CancellationToken.None);
        await commitAfterAbort.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*the host stopped*");
    }

    private sealed record TaggedValue(int Value) : ISqlParameterValue
    {
        public void ApplyTo(DbParameter parameter) => parameter.Value = $"tag:{Value}";
    }

    private sealed class FakeTransactionDriver(TimeSpan holdWaitTimeout) : IRelationalTransactionDriver
    {
        public TimeSpan HoldWaitTimeout => holdWaitTimeout;
        public List<FakeDbConnection> Connections { get; } = [];

        public string ResolveUnitKey(string connectionString, string source) => $"{connectionString}|{source}";

        public async Task<DbConnection> OpenDedicatedConnection(string connectionString, string source, CancellationToken ct)
        {
            var conn = new FakeDbConnection();
            await conn.OpenAsync(ct);
            lock (Connections) Connections.Add(conn);
            return conn;
        }

        public async Task<DbTransaction> BeginAtomicTransaction(DbConnection connection, CancellationToken ct) =>
            await connection.BeginTransactionAsync(ct);

        public async Task<(DbTransaction Transaction, Func<ValueTask>? ReleaseLock)> BeginHeldTransaction(
            DbConnection connection,
            string unitKey,
            TimeSpan waitTimeout,
            CancellationToken ct)
        {
            var tx = await connection.BeginTransactionAsync(ct);
            return (tx, null);
        }

        public Exception CreateHoldTimeoutException(TimeSpan waitTimeout) =>
            new TimeoutException($"Held transaction timed out after {waitTimeout}.");
    }

    private sealed class FakeDbConnection(object?[][]? rows = null) : DbConnection
    {
        private ConnectionState _state = ConnectionState.Closed;
        private string _connectionString = string.Empty;

        public List<FakeDbTransaction> Transactions { get; } = [];
        public FakeDbCommand? LastCommand { get; private set; }

        [AllowNull]
        public override string ConnectionString
        {
            get => _connectionString;
            set => _connectionString = value ?? string.Empty;
        }

        public override string Database => "fake";
        public override string DataSource => "fake";
        public override string ServerVersion => "1.0";
        public override ConnectionState State => _state;

        public override void ChangeDatabase(string databaseName) { }
        public override void Close() => _state = ConnectionState.Closed;
        public override void Open() => _state = ConnectionState.Open;

        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
        {
            var tx = new FakeDbTransaction(this, isolationLevel);
            Transactions.Add(tx);
            return tx;
        }

        protected override DbCommand CreateDbCommand()
        {
            LastCommand = new FakeDbCommand(rows ?? []) { DbConnectionRef = this };
            return LastCommand;
        }
    }

    private sealed class FakeDbTransaction(FakeDbConnection connection, IsolationLevel isolationLevel) : DbTransaction
    {
        private bool _disposed;
        public bool Committed { get; private set; }
        public bool RolledBack { get; private set; }

        public override IsolationLevel IsolationLevel => isolationLevel;
        protected override DbConnection DbConnection => connection;

        public override void Commit() => Committed = true;
        public override void Rollback() => RolledBack = true;

        protected override void Dispose(bool disposing)
        {
            if (!_disposed && disposing && !Committed) RolledBack = true;
            _disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class FakeDbCommand(object?[][]? rows = null) : DbCommand
    {
        private readonly FakeDbParameterCollection _parameters = new();
        private string _commandText = string.Empty;

        public FakeDbConnection? DbConnectionRef { get; set; }
        public bool WasCancelled { get; private set; }

        [AllowNull]
        public override string CommandText
        {
            get => _commandText;
            set => _commandText = value ?? string.Empty;
        }

        public override int CommandTimeout { get; set; } = 30;
        public override CommandType CommandType { get; set; } = CommandType.Text;
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get => DbConnectionRef; set => DbConnectionRef = value as FakeDbConnection; }
        protected override DbParameterCollection DbParameterCollection => _parameters;
        protected override DbTransaction? DbTransaction { get; set; }

        public override void Cancel() => WasCancelled = true;
        public override int ExecuteNonQuery() => 1;
        public override object? ExecuteScalar() => rows is { Length: > 0 } && rows[0].Length > 0 ? rows[0][0] : null;
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new FakeDbParameter();
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => new FakeDbDataReader(rows ?? []);
    }

    private sealed class FakeDbParameterCollection : DbParameterCollection
    {
        private readonly List<DbParameter> _items = [];

        public override int Count => _items.Count;
        public override object SyncRoot => ((ICollection)_items).SyncRoot;

        public override int Add(object value)
        {
            _items.Add((DbParameter)value);
            return _items.Count - 1;
        }

        public override void AddRange(Array values)
        {
            foreach (var v in values) Add(v!);
        }

        public override void Clear() => _items.Clear();
        public override bool Contains(object value) => _items.Contains((DbParameter)value);
        public override bool Contains(string value) => IndexOf(value) >= 0;
        public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);
        public override IEnumerator GetEnumerator() => _items.GetEnumerator();
        protected override DbParameter GetParameter(int index) => _items[index];
        protected override DbParameter GetParameter(string parameterName) => _items[IndexOf(parameterName)];
        public override int IndexOf(object value) => _items.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName) => _items.FindIndex(p => string.Equals(p.ParameterName, parameterName, StringComparison.Ordinal));
        public override void Insert(int index, object value) => _items.Insert(index, (DbParameter)value);
        public override void Remove(object value) => _items.Remove((DbParameter)value);
        public override void RemoveAt(int index) => _items.RemoveAt(index);
        public override void RemoveAt(string parameterName) => _items.RemoveAt(IndexOf(parameterName));
        protected override void SetParameter(int index, DbParameter value) => _items[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) => _items[IndexOf(parameterName)] = value;
    }

    private sealed class FakeDbParameter : DbParameter
    {
        private string _name = string.Empty;
        private string _sourceColumn = string.Empty;

        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;
        public override bool IsNullable { get; set; }

        [AllowNull]
        public override string ParameterName
        {
            get => _name;
            set => _name = value ?? string.Empty;
        }

        public override int Size { get; set; }

        [AllowNull]
        public override string SourceColumn
        {
            get => _sourceColumn;
            set => _sourceColumn = value ?? string.Empty;
        }

        public override bool SourceColumnNullMapping { get; set; }
        public override object? Value { get; set; }
        public override void ResetDbType() { }
    }

    private sealed class FakeDbDataReader(object?[][] rows) : DbDataReader
    {
        private int _index = -1;

        public override int FieldCount => rows.Length > 0 ? rows[0].Length : 2;
        public override int RecordsAffected => 0;
        public override bool HasRows => rows.Length > 0;
        public override bool IsClosed => false;
        public override int Depth => 0;

        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => GetValue(GetOrdinal(name));
        public override bool GetBoolean(int ordinal) => Convert.ToBoolean(GetValue(ordinal));
        public override byte GetByte(int ordinal) => Convert.ToByte(GetValue(ordinal));
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => 0;
        public override char GetChar(int ordinal) => Convert.ToChar(GetValue(ordinal));
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => 0;
        public override string GetDataTypeName(int ordinal) => GetFieldType(ordinal).Name;
        public override DateTime GetDateTime(int ordinal) => Convert.ToDateTime(GetValue(ordinal));
        public override decimal GetDecimal(int ordinal) => Convert.ToDecimal(GetValue(ordinal));
        public override double GetDouble(int ordinal) => Convert.ToDouble(GetValue(ordinal));
        public override Type GetFieldType(int ordinal) => GetValue(ordinal)?.GetType() ?? typeof(object);
        public override float GetFloat(int ordinal) => Convert.ToSingle(GetValue(ordinal));
        public override Guid GetGuid(int ordinal) => (Guid)GetValue(ordinal)!;
        public override short GetInt16(int ordinal) => Convert.ToInt16(GetValue(ordinal));
        public override int GetInt32(int ordinal) => Convert.ToInt32(GetValue(ordinal));
        public override long GetInt64(int ordinal) => Convert.ToInt64(GetValue(ordinal));
        public override string GetName(int ordinal) => ordinal == 0 ? "Id" : "Name";
        public override int GetOrdinal(string name) => string.Equals(name, "Id", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        public override string GetString(int ordinal) => Convert.ToString(GetValue(ordinal)) ?? string.Empty;
        public override object GetValue(int ordinal) => rows[_index][ordinal] ?? DBNull.Value;
        public override int GetValues(object[] values)
        {
            var count = Math.Min(values.Length, FieldCount);
            for (var i = 0; i < count; i++) values[i] = GetValue(i);
            return count;
        }
        public override bool IsDBNull(int ordinal) => rows[_index][ordinal] is null or DBNull;
        public override bool NextResult() => false;
        public override bool Read() => ++_index < rows.Length;
        public override IEnumerator GetEnumerator() => new DbEnumerator(this);
    }
}
