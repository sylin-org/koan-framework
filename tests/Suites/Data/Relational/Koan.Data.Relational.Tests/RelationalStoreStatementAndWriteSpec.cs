using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Capabilities;
using Koan.Core.Failures;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.Relational.Tests;

public sealed class RelationalStoreStatementAndWriteSpec
{
    private const int UniqueErrNo = 2627;

    [Fact]
    public async Task StatementCompiler_builds_fixed_variant_statements_and_memoizes_guards_and_patch_clauses()
    {
        var db = new FakeDb();
        var dialect = new TestJsonRelationalDialect(
            "test-rl6",
            new StoreProfile(maxParameters: 100, failures: UniqueMap()));
        await using var sp = BuildHost(dialect, db, out var factory);

        // Trigger binding creation via Data facade so the real IDataStoreBinding is issued cleanly.
        _ = await Data<DocRecord, string>.Count(TestContext.Current.CancellationToken);
        var store = factory.RequireStore<DocRecord, string>();
        var route = await store.EnsureRoute(factory.RequireBinding<DocRecord>().BaseContainer, CancellationToken.None);

        route.QualifiedTable.Quoted.Should().Be($"\"{route.TableName}\"");
        route.GetByIdSql.Should().Contain("SELECT").And.Contain("WHERE").And.Contain("LIMIT 1");
        route.ExistsByIdSql.Should().Contain("SELECT 1 FROM").And.Contain("LIMIT 1");
        route.DeleteByIdSql.Should().StartWith($"DELETE FROM {route.QualifiedTable.Quoted} WHERE ");
        route.DeleteAllSql.Should().Be($"DELETE FROM {route.QualifiedTable.Quoted}");
        route.StandardWrite.InsertSql.Should().Contain("INSERT INTO").And.Contain("VALUES");
        route.StandardWrite.UpsertUnguardedSql.Should().Contain("ON CONFLICT").And.Contain("DO UPDATE SET");
        route.StandardWrite.BulkPrefixSql.Should().StartWith($"INSERT INTO {route.QualifiedTable.Quoted}");
        route.StandardWrite.FormatBulkRowTuple(rowIndex: 0, prefix: "@", store.BindingPlan.JsonPaths).Should().Contain("@bulk_0_0");

        store.BindingPlan.JsonPaths.Should().NotBeNull();
        store.BindingPlan.HoldLock.Should().BeNull();
        var boundCaps = CapabilityBinding.Of(store);
        boundCaps.Get<IPartialWrite<DocRecord, string>>().Should().NotBeNull();
        boundCaps.Get<IFastClear>().Should().BeNull();
        boundCaps.Get<IFastCount<DocRecord, string>>().Should().BeNull();
        boundCaps.Get<ILexicalStore<DocRecord, string>>().Should().BeNull();

        // Filter guard bounded memo hits cleanly across calls with the same shape (returns identical cached string instance).
        var (g1, v1) = route.TranslateGuard(Filter.Eq(nameof(DocRecord.Title), "alpha"));
        var (g2, v2) = route.TranslateGuard(Filter.Eq(nameof(DocRecord.Title), "beta"));
        ReferenceEquals(g1, g2).Should().BeTrue();
        v1.Should().Equal("alpha");
        v2.Should().Equal("beta");

        // Patch SET template memoization.
        var patch1 = route.GetOrCompilePatchSet(new Dictionary<string, object?> { [nameof(DocRecord.Title)] = "a" });
        var patch2 = route.GetOrCompilePatchSet(new Dictionary<string, object?> { [nameof(DocRecord.Title)] = "b" });
        ReferenceEquals(patch1, patch2).Should().BeTrue();
    }

    [Fact]
    public async Task BulkWriter_chunks_multi_row_statements_by_StoreProfile_MaxParameters()
    {
        var db = new FakeDb();
        // DocRecord has 2 root columns (Id, Json); budget = MaxParameters(12) => <= 6 rows per multi-row batch.
        var dialect = new TestJsonRelationalDialect(
            "test-rl6",
            new StoreProfile(maxParameters: 12, failures: UniqueMap()));
        await using var sp = BuildHost(dialect, db, out _);

        var items = Enumerable.Range(0, 11)
            .Select(i => new DocRecord { Id = $"id-{i}", Title = $"t-{i}" })
            .ToArray();

        await Data<DocRecord, string>.UpsertMany(items, TestContext.Current.CancellationToken);

        db.ExecutedCommands.Count.Should().BeGreaterThan(1, "11 rows x 2 params exceed MaxParameters=12 and must chunk");
        foreach (var cmd in db.ExecutedCommands)
            cmd.ParamCount.Should().BeLessThanOrEqualTo(12);
        db.MultiRowRowsWritten.Should().Be(11);
    }

    [Fact]
    public async Task GuardedWrite_OnConflict_inserts_updates_owned_and_throws_CrossScopeWriteException_on_foreign_row()
    {
        var db = new FakeDb { Rows = { ["k1"] = "tenant-a" } };
        var dialect = new TestJsonRelationalDialect(
            "test-rl6",
            new StoreProfile(maxParameters: 1000, failures: UniqueMap()));
        await using var sp = BuildHost(dialect, db, out var factory);

        _ = await Data<DocRecord, string>.Count(TestContext.Current.CancellationToken);
        var store = factory.RequireStore<DocRecord, string>();
        var route = await store.EnsureRoute(factory.RequireBinding<DocRecord>().BaseContainer, CancellationToken.None);
        await using var session = await store.OpenSession(CancellationToken.None);

        var tenantAGuard = Filter.On(FieldPath.Managed("__koan_tenant", typeof(string)), FilterOperator.Eq, FilterValue.Of("tenant-a"));
        var tenantBGuard = Filter.On(FieldPath.Managed("__koan_tenant", typeof(string)), FilterOperator.Eq, FilterValue.Of("tenant-b"));

        var owned = new StoredRecord<DocRecord>(
            new DocRecord { Id = "k1", Title = "mine" },
            new Dictionary<string, object?> { ["__koan_tenant"] = "tenant-a" },
            null);
        await RelationalGuardedWrite.SaveOne(store, session, route, owned, CancellationToken.None, tenantAGuard);
        db.ExecutedCommands.Last().Sql.Should().Contain("ON CONFLICT").And.Contain("DO UPDATE SET").And.Contain("WHERE");

        // Unscoped override stamp (e.g. soft delete): guard is null, managed stamp is persisted without rejecting existing row.
        var softDeleted = new StoredRecord<DocRecord>(
            new DocRecord { Id = "k1", Title = "mine" },
            new Dictionary<string, object?> { ["__koan_deleted"] = true },
            null);
        await RelationalGuardedWrite.SaveOne(store, session, route, softDeleted, CancellationToken.None, guard: null);
        db.Rows["k1"] = "tenant-a";

        var foreign = new StoredRecord<DocRecord>(
            new DocRecord { Id = "k1", Title = "hijack" },
            new Dictionary<string, object?> { ["__koan_tenant"] = "tenant-b" },
            null);
        await FluentActions.Invoking(() => RelationalGuardedWrite.SaveOne(store, session, route, foreign, CancellationToken.None, tenantBGuard))
            .Should().ThrowAsync<CrossScopeWriteException>();
    }

    [Fact]
    public async Task GuardedWrite_UpdateThenInsert_retries_once_on_unique_conflict_and_rejects_cross_scope()
    {
        var db = new FakeDb();
        var dialect = new UpdateThenInsertTestDialect(UniqueMap());
        await using var sp = BuildHost(dialect, db, out var factory);

        _ = await Data<DocRecord, string>.Count(TestContext.Current.CancellationToken);
        var store = factory.RequireStore<DocRecord, string>();
        var route = await store.EnsureRoute(factory.RequireBinding<DocRecord>().BaseContainer, CancellationToken.None);
        await using var session = await store.OpenSession(CancellationToken.None);

        var tenantAGuard = Filter.On(FieldPath.Managed("__koan_tenant", typeof(string)), FilterOperator.Eq, FilterValue.Of("tenant-a"));
        var tenantBGuard = Filter.On(FieldPath.Managed("__koan_tenant", typeof(string)), FilterOperator.Eq, FilterValue.Of("tenant-b"));

        // 1. Insert new row under tenant-a
        var first = new StoredRecord<DocRecord>(
            new DocRecord { Id = "r1", Title = "v1" },
            new Dictionary<string, object?> { ["__koan_tenant"] = "tenant-a" },
            null);
        await RelationalGuardedWrite.SaveOne(store, session, route, first, CancellationToken.None, tenantAGuard);
        db.Rows["r1"].Should().Be("tenant-a");

        // 2. Concurrent insert race: UPDATE matches 0, INSERT throws UniqueErrNo, retry UPDATE succeeds!
        db.SimulateConcurrentInsertThenConflictForKey = "r2";
        var race = new StoredRecord<DocRecord>(
            new DocRecord { Id = "r2", Title = "raced" },
            new Dictionary<string, object?> { ["__koan_tenant"] = "tenant-a" },
            null);
        await RelationalGuardedWrite.SaveOne(store, session, route, race, CancellationToken.None, tenantAGuard);
        db.Rows["r2"].Should().Be("tenant-a");
        db.ExecutedCommands.Select(static c => c.Sql).Should().Contain(static sql => sql.StartsWith("UPDATE ", StringComparison.Ordinal));

        // 3. Cross-scope conflict: row r1 belongs to tenant-a; tenant-b UPDATE affects 0, INSERT hits UniqueErrNo, retry UPDATE affects 0 -> CrossScopeWriteException!
        var intrusion = new StoredRecord<DocRecord>(
            new DocRecord { Id = "r1", Title = "intrude" },
            new Dictionary<string, object?> { ["__koan_tenant"] = "tenant-b" },
            null);
        await FluentActions.Invoking(() => RelationalGuardedWrite.SaveOne(store, session, route, intrusion, CancellationToken.None, tenantBGuard))
            .Should().ThrowAsync<CrossScopeWriteException>();
    }

    private static FailureMap UniqueMap() => new FailureMap(
            (UniqueErrNo.ToString(), new FailureMeaning(AdapterFailureKind.Conflict, DataFailureKind.UniqueConflict)))
        .For<FakeUniqueDbException>(_ => [UniqueErrNo.ToString()],
            (UniqueErrNo.ToString(), new FailureMeaning(AdapterFailureKind.Conflict, DataFailureKind.UniqueConflict)));

    private static ServiceProvider BuildHost(
        IRelationalDialect dialect,
        FakeDb db,
        out TestStoreFactory factory)
    {
        factory = new TestStoreFactory(dialect, db);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = dialect.ProviderName
            })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddKoan();
        services.AddSingleton<IDataStoreFactory>(factory);
        var sp = services.BuildServiceProvider();
        Koan.Core.Hosting.App.AppHost.Current = sp;
        return sp;
    }

    private sealed class TestStoreFactory(IRelationalDialect dialect, FakeDb db) : IDataStoreFactory
    {
        private readonly Dictionary<Type, object> _stores = new();
        private readonly Dictionary<Type, IDataStoreBinding> _bindings = new();

        public string Provider => dialect.ProviderName;
        public StoreProfile Profile => dialect.Store;

        public IDataStore<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, IDataStoreBinding binding)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
        {
            _bindings[typeof(TEntity)] = binding;
            var connector = new FakeConnector(db);
            var route = new RelationalRoute(binding.Source, "fake://db", $"{binding.Source}:fake");
            var store = new RelationalStore<TEntity, TKey>(services, binding, new RelationalStoreContext
            {
                Dialect = dialect,
                Connector = connector,
                Route = route,
                SchemaPolicy = new RelationalSchemaPolicy { DefaultSchema = "main" },
                CreateDdlSession = () => new ReadyDdl(dialect),
                JsonTextColumnsQueryable = true
            });
            _stores[typeof(TEntity)] = store;
            return store;
        }

        private sealed class FakeConnector(FakeDb db) : IRelationalConnector
        {
            public ValueTask<DbConnection> Open(RelationalRoute route, ConnectionUse use, CancellationToken ct = default)
                => ValueTask.FromResult<DbConnection>(new FakeConnection(db));

            public void OnOpen(RelationalRoute route, Func<DbConnection, CancellationToken, ValueTask> initializer) { }
        }

        public RelationalStore<TEntity, TKey> RequireStore<TEntity, TKey>()
            where TEntity : class, IEntity<TKey>
            where TKey : notnull =>
            (RelationalStore<TEntity, TKey>)_stores[typeof(TEntity)];

        public IDataStoreBinding RequireBinding<TEntity>() => _bindings[typeof(TEntity)];

        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new();
    }

    private sealed class UpdateThenInsertTestDialect(FailureMap map)
        : TestJsonRelationalDialect("test-update-insert", new StoreProfile(maxParameters: 100, failures: map))
    {
        public override UpsertShape Upsert => UpsertShape.UpdateThenInsert;
    }

    public sealed class DocRecord : IEntity<string>
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
    }

    private sealed class FakeUniqueDbException() : DbException("duplicate") { }

    private sealed class FakeDb
    {
        public Dictionary<string, string> Rows { get; } = new(StringComparer.Ordinal);
        public string? SimulateConcurrentInsertThenConflictForKey { get; set; }
        public List<(string Sql, int ParamCount)> ExecutedCommands { get; } = [];
        public int MultiRowRowsWritten { get; set; }
    }

    private sealed class FakeConnection(FakeDb db) : DbConnection
    {
        [AllowNull]
        public override string ConnectionString { get; set; } = "";
        public override string Database => "fake";
        public override string DataSource => "fake";
        public override string ServerVersion => "1.0";
        public override ConnectionState State => ConnectionState.Open;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() { }
        public override void Open() { }
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => new FakeTransaction(this);
        protected override DbCommand CreateDbCommand() => new FakeCommand(db, this);
    }

    private sealed class FakeTransaction(DbConnection connection) : DbTransaction
    {
        public override IsolationLevel IsolationLevel => IsolationLevel.Serializable;
        protected override DbConnection? DbConnection => connection;
        public override void Commit() { }
        public override void Rollback() { }
    }

    private sealed class FakeCommand(FakeDb db, DbConnection connection) : DbCommand
    {
        private readonly FakeParamCollection _params = new();
        [AllowNull]
        public override string CommandText { get; set; } = "";
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; }
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; } = connection;
        protected override DbParameterCollection DbParameterCollection => _params;
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() { }
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new FakeParam();

        public override int ExecuteNonQuery()
        {
            db.ExecutedCommands.Add((CommandText, _params.Count));
            var values = _params.Cast<DbParameter>().ToDictionary(p => p.ParameterName, p => p.Value, StringComparer.OrdinalIgnoreCase);

            if (CommandText.StartsWith("UPDATE ", StringComparison.Ordinal))
            {
                var key = Convert.ToString(values.GetValueOrDefault("@key_0"))!;
                if (db.SimulateConcurrentInsertThenConflictForKey == key && !db.Rows.ContainsKey(key))
                    return 0;
                if (!db.Rows.TryGetValue(key, out var existingScope))
                    return 0;
                if (values.TryGetValue("@p0", out var mg) && !string.Equals(existingScope, Convert.ToString(mg), StringComparison.Ordinal))
                    return 0;
                return 1;
            }

            if (CommandText.StartsWith("INSERT INTO ", StringComparison.Ordinal))
            {
                if (CommandText.Contains("ON CONFLICT", StringComparison.Ordinal))
                {
                    if (values.ContainsKey("@bulk_0_0"))
                    {
                        var rowCount = 0;
                        while (values.ContainsKey($"@bulk_{rowCount}_0"))
                        {
                            var k = Convert.ToString(values[$"@bulk_{rowCount}_0"])!;
                            db.Rows[k] = "";
                            rowCount++;
                        }
                        db.MultiRowRowsWritten += rowCount;
                        return rowCount;
                    }

                    var id = Convert.ToString(values.GetValueOrDefault("@c0"))!;
                    if (values.TryGetValue("@p0", out var expectedScope) &&
                        db.Rows.TryGetValue(id, out var currentScope) &&
                        !string.Equals(currentScope, Convert.ToString(expectedScope), StringComparison.Ordinal))
                    {
                        return 0;
                    }
                    db.Rows[id] = values.TryGetValue("@p0", out var s) ? Convert.ToString(s) ?? "" : ExtractScope(values);
                    return 1;
                }

                var insertId = Convert.ToString(values.GetValueOrDefault("@c0"))!;
                var mgScope = ExtractScope(values);
                if (db.SimulateConcurrentInsertThenConflictForKey == insertId)
                {
                    db.SimulateConcurrentInsertThenConflictForKey = null;
                    db.Rows[insertId] = mgScope.Length == 0 ? "tenant-a" : mgScope;
                    throw new FakeUniqueDbException();
                }
                if (db.Rows.ContainsKey(insertId))
                    throw new FakeUniqueDbException();
                db.Rows[insertId] = mgScope;
                return 1;
            }

            return 0;
        }

        private static string ExtractScope(Dictionary<string, object?> values)
        {
            if (values.TryGetValue("@p0", out var m) && m is not null)
                return Convert.ToString(m) ?? "";
            if (values.TryGetValue("@c1", out var jsonObj) && jsonObj is string json)
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("__koan_tenant", out var tenant))
                    return tenant.GetString() ?? "";
            }
            return "";
        }

        public override object? ExecuteScalar() => 0L;
        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => new EmptyReader();
    }

    private sealed class EmptyReader : DbDataReader
    {
        public override int FieldCount => 0;
        public override int RecordsAffected => 0;
        public override bool HasRows => false;
        public override bool IsClosed => false;
        public override int Depth => 0;
        public override object this[int ordinal] => throw new NotSupportedException();
        public override object this[string name] => throw new NotSupportedException();
        public override bool Read() => false;
        public override bool NextResult() => false;
        public override bool GetBoolean(int ordinal) => throw new NotSupportedException();
        public override byte GetByte(int ordinal) => throw new NotSupportedException();
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override char GetChar(int ordinal) => throw new NotSupportedException();
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override string GetDataTypeName(int ordinal) => "";
        public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();
        public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();
        public override double GetDouble(int ordinal) => throw new NotSupportedException();
        public override Type GetFieldType(int ordinal) => typeof(object);
        public override float GetFloat(int ordinal) => throw new NotSupportedException();
        public override Guid GetGuid(int ordinal) => throw new NotSupportedException();
        public override short GetInt16(int ordinal) => throw new NotSupportedException();
        public override int GetInt32(int ordinal) => throw new NotSupportedException();
        public override long GetInt64(int ordinal) => throw new NotSupportedException();
        public override string GetName(int ordinal) => "";
        public override int GetOrdinal(string name) => -1;
        public override string GetString(int ordinal) => throw new NotSupportedException();
        public override object GetValue(int ordinal) => throw new NotSupportedException();
        public override int GetValues(object[] values) => 0;
        public override bool IsDBNull(int ordinal) => true;
        public override IEnumerator GetEnumerator() => Array.Empty<object>().GetEnumerator();
    }

    private sealed class FakeParam : DbParameter
    {
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; }
        public override bool IsNullable { get; set; }
        [AllowNull]
        public override string ParameterName { get; set; } = "";
        [AllowNull]
        public override string SourceColumn { get; set; } = "";
        public override object? Value { get; set; }
        public override bool SourceColumnNullMapping { get; set; }
        public override int Size { get; set; }
        public override void ResetDbType() { }
    }

    private sealed class FakeParamCollection : DbParameterCollection
    {
        private readonly List<DbParameter> _list = [];
        public override int Count => _list.Count;
        public override object SyncRoot => _list;
        public override int Add(object value) { _list.Add((DbParameter)value); return _list.Count - 1; }
        public override void AddRange(Array values) { foreach (var v in values) Add(v); }
        public override void Clear() => _list.Clear();
        public override bool Contains(object value) => _list.Contains((DbParameter)value);
        public override bool Contains(string value) => IndexOf(value) >= 0;
        public override void CopyTo(Array array, int index) => ((ICollection)_list).CopyTo(array, index);
        public override IEnumerator GetEnumerator() => _list.GetEnumerator();
        public override int IndexOf(object value) => _list.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName) => _list.FindIndex(p => p.ParameterName == parameterName);
        public override void Insert(int index, object value) => _list.Insert(index, (DbParameter)value);
        public override void Remove(object value) => _list.Remove((DbParameter)value);
        public override void RemoveAt(int index) => _list.RemoveAt(index);
        public override void RemoveAt(string parameterName) { var i = IndexOf(parameterName); if (i >= 0) RemoveAt(i); }
        protected override DbParameter GetParameter(int index) => _list[index];
        protected override DbParameter GetParameter(string parameterName) => _list[IndexOf(parameterName)];
        protected override void SetParameter(int index, DbParameter value) => _list[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) => _list[IndexOf(parameterName)] = value;
    }

    private sealed class ReadyDdl(IRelationalDialect dialect) : IRelationalDdlSession
    {
        public Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default)
        {
            var cols = table.Columns.ToDictionary(
                static c => c.Name,
                c => (RelationalColumnState?)new RelationalColumnState(
                    c.Name,
                    Nullable: !c.IsIdentity,
                    IsGenerated: c.IsGenerated,
                    IsProjected: c.IsProjected,
                    dialect.StoreType(c))
                {
                    Family = dialect.FamilyOf(dialect.StoreType(c))
                },
                StringComparer.Ordinal);
            return Task.FromResult<RelationalTableShape?>(new RelationalTableShape(cols, table.Identity));
        }

        public Task Create(RelationalTableDefinition table, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default) => Task.CompletedTask;
    }
}
