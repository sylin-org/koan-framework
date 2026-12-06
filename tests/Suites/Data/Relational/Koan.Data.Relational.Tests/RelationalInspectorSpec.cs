using System.Collections;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Relational.Ado;
using Xunit;

namespace Koan.Data.Relational.Tests;

public sealed class RelationalInspectorSpec
{
    [Fact]
    public async Task Containers_pages_with_take_plus_one_continuation_and_projects_traits()
    {
        var inspector = new FakeRelationalInspector(
            new TestRelationalDialect("fake"),
            source: "Default",
            sourceWritable: true,
            onQuery: (sql, parameters) =>
            {
                parameters.Items.Should().Contain(p => p.Key == "p0" && Equals(p.Value, 3));
                var offset = (int)parameters.Items.Single(p => p.Key == "p1").Value!;
                return offset == 0
                    ?
                    [
                        ["public", "alpha", "BASE TABLE"],
                        ["public", "beta", "VIEW"],
                        ["public", "gamma", "BASE TABLE"]
                    ]
                    : [["public", "gamma", "BASE TABLE"]];
            });

        var page1 = await inspector.Containers(2, null, TestContext.Current.CancellationToken);
        page1.Completion.Should().Be(StorageContainerPageCompletion.MoreAvailable);
        page1.ProviderContinuation.Should().Be("2");
        page1.Containers.Should().HaveCount(2);

        page1.Containers[0].DisplayPath.Should().Be("public/alpha");
        page1.Containers[0].Traits.Should().Be(StorageContainerTraits.Records | StorageContainerTraits.Physical);
        page1.Containers[0].EffectiveOperations.Should().Be(
            StorageContainerOperations.Describe | StorageContainerOperations.Sample |
            StorageContainerOperations.Query | StorageContainerOperations.Write);

        page1.Containers[1].DisplayPath.Should().Be("public/beta");
        page1.Containers[1].Traits.Should().Be(
            StorageContainerTraits.Records | StorageContainerTraits.Virtual | StorageContainerTraits.ReadOnly);
        page1.Containers[1].EffectiveOperations.Should().Be(
            StorageContainerOperations.Describe | StorageContainerOperations.Sample | StorageContainerOperations.Query);

        var page2 = await inspector.Containers(2, page1.ProviderContinuation, TestContext.Current.CancellationToken);
        page2.Completion.Should().Be(StorageContainerPageCompletion.Complete);
        page2.ProviderContinuation.Should().BeNull();
        page2.Containers.Should().ContainSingle().Which.Address.Name.Should().Be("gamma");
    }

    [Fact]
    public async Task Containers_marks_physical_containers_read_only_when_source_is_not_writable()
    {
        var inspector = new FakeRelationalInspector(
            new TestRelationalDialect("fake"),
            source: "ReadSource",
            sourceWritable: false,
            onQuery: (_, _) => [[null, "orders", "table"]]);

        var page = await inspector.Containers(10, null, TestContext.Current.CancellationToken);
        var descriptor = page.Containers.Should().ContainSingle().Which;
        descriptor.DisplayPath.Should().Be("orders");
        descriptor.Traits.Should().Be(
            StorageContainerTraits.Records | StorageContainerTraits.Physical | StorageContainerTraits.ReadOnly);
        descriptor.EffectiveOperations.Should().Be(
            StorageContainerOperations.Describe | StorageContainerOperations.Sample | StorageContainerOperations.Query);
    }

    [Fact]
    public async Task Containers_rejects_invalid_take_and_invalid_continuation()
    {
        var inspector = new FakeRelationalInspector(new TestRelationalDialect("fake"), "Default", true);

        await FluentActions.Awaiting(() => inspector.Containers(0, null))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
        await FluentActions.Awaiting(() => inspector.Containers(10, "not-an-int"))
            .Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => inspector.Containers(10, "-1"))
            .Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Describe_and_sample_use_dialect_select_shape_and_neutral_reader()
    {
        var seenSql = new List<string>();
        var inspector = new FakeRelationalInspector(
            new ShapeDialect(SelectShape.Top),
            source: "Default",
            sourceWritable: true,
            onQuery: (sql, _) =>
            {
                seenSql.Add(sql);
                return [[1, "first"], [2, "second"]];
            });

        var reference = new RelationalContainerReference("Default", StorageAddress.From("dbo", "items"), "BASE TABLE");
        var described = await inspector.Describe(reference, TestContext.Current.CancellationToken);
        described.RecordShape!.Select(field => field.Name).Should().Equal("Id", "Name");
        seenSql[0].Should().Be("SELECT TOP (0) * FROM [dbo].[items]");

        await using var reader = await inspector.Sample(reference, 1, TestContext.Current.CancellationToken);
        var first = await reader.Read(TestContext.Current.CancellationToken);
        var second = await reader.Read(TestContext.Current.CancellationToken);
        first.Should().NotBeNull();
        first!.Get<string>(1).Should().Be("first");
        second.Should().BeNull();
        reader.Completion.Should().Be(NeutralRecordReaderCompletion.ProviderLimit);
        seenSql[1].Should().Be("SELECT TOP (@p0) * FROM [dbo].[items]");
    }

    [Fact]
    public async Task Describe_rejects_reference_from_another_source()
    {
        var inspector = new FakeRelationalInspector(new TestRelationalDialect("fake"), "Default", true);
        var foreign = new RelationalContainerReference("Other", StorageAddress.From("items"), "table");

        await FluentActions.Awaiting(() => inspector.Describe(foreign))
            .Should().ThrowAsync<StorageReferenceSourceMismatchException>();
    }

    private sealed class ShapeDialect(SelectShape shape) : TestRelationalDialect("sqlserver")
    {
        public override SqlName Quote(ColumnName name) =>
            new($"[{name.Value}]");

        public override SelectShape Select => shape;
    }

    private sealed class FakeRelationalInspector : RelationalInspector
    {
        private readonly Func<string, SqlParameters, object?[][]> _onQuery;

        public FakeRelationalInspector(
            IRelationalDialect dialect,
            string source,
            bool sourceWritable,
            Func<string, SqlParameters, object?[][]>? onQuery = null)
            : base(dialect, source, sourceWritable)
        {
            _onQuery = onQuery ?? ((_, _) => []);
        }

        public override Task<StorageContainerReference> Resolve(StorageAddress address, CancellationToken ct = default) =>
            Task.FromResult<StorageContainerReference>(ContainerReference(null, address.Name, "table"));

        protected override Task<DbConnection> Open(CancellationToken ct) =>
            Task.FromResult<DbConnection>(new FakeConnection(_onQuery));

        protected override CatalogListingQuery CatalogQuery(int takePlusOne, int offset) => new(
            $"SELECT schema, name, kind LIMIT {Dialect.Parameter(0)} OFFSET {Dialect.Parameter(1)}",
            SqlParameters.Positional([takePlusOne, offset, StoreMarker.Name]),
            static reader => (
                reader.IsDBNull(0) ? null : reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2)));
    }

    private sealed class FakeConnection(Func<string, SqlParameters, object?[][]> onQuery) : DbConnection
    {
        private ConnectionState _state = ConnectionState.Open;

        [AllowNull]
        public override string ConnectionString { get; set; } = string.Empty;
        public override string Database => "fake";
        public override string DataSource => "fake";
        public override string ServerVersion => "1.0";
        public override ConnectionState State => _state;
        public override void ChangeDatabase(string databaseName) { }
        public override void Close() => _state = ConnectionState.Closed;
        public override void Open() => _state = ConnectionState.Open;
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => new FakeCommand(onQuery);
    }

    private sealed class FakeCommand(Func<string, SqlParameters, object?[][]> onQuery) : DbCommand
    {
        private readonly FakeParamCollection _parameters = new();
        [AllowNull]
        public override string CommandText { get; set; } = string.Empty;
        public override int CommandTimeout { get; set; }
        public override CommandType CommandType { get; set; } = CommandType.Text;
        public override bool DesignTimeVisible { get; set; }
        public override UpdateRowSource UpdatedRowSource { get; set; }
        protected override DbConnection? DbConnection { get; set; }
        protected override DbParameterCollection DbParameterCollection => _parameters;
        protected override DbTransaction? DbTransaction { get; set; }
        public override void Cancel() { }
        public override int ExecuteNonQuery() => 0;
        public override object? ExecuteScalar() => null;
        public override void Prepare() { }
        protected override DbParameter CreateDbParameter() => new FakeParam();

        protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior)
        {
            var captured = new SqlParameters();
            foreach (DbParameter parameter in _parameters)
                captured.Add(parameter.ParameterName, parameter.Value);
            return new FakeReader(onQuery(CommandText, captured));
        }
    }

    private sealed class FakeParamCollection : DbParameterCollection
    {
        private readonly List<DbParameter> _items = [];
        public override int Count => _items.Count;
        public override object SyncRoot => ((ICollection)_items).SyncRoot;
        public override int Add(object value) { _items.Add((DbParameter)value); return _items.Count - 1; }
        public override void AddRange(Array values) { foreach (var item in values) Add(item!); }
        public override void Clear() => _items.Clear();
        public override bool Contains(object value) => _items.Contains((DbParameter)value);
        public override bool Contains(string value) => IndexOf(value) >= 0;
        public override void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);
        public override IEnumerator GetEnumerator() => _items.GetEnumerator();
        protected override DbParameter GetParameter(int index) => _items[index];
        protected override DbParameter GetParameter(string parameterName) => _items[IndexOf(parameterName)];
        public override int IndexOf(object value) => _items.IndexOf((DbParameter)value);
        public override int IndexOf(string parameterName) => _items.FindIndex(p => p.ParameterName == parameterName);
        public override void Insert(int index, object value) => _items.Insert(index, (DbParameter)value);
        public override void Remove(object value) => _items.Remove((DbParameter)value);
        public override void RemoveAt(int index) => _items.RemoveAt(index);
        public override void RemoveAt(string parameterName) => _items.RemoveAt(IndexOf(parameterName));
        protected override void SetParameter(int index, DbParameter value) => _items[index] = value;
        protected override void SetParameter(string parameterName, DbParameter value) => _items[IndexOf(parameterName)] = value;
    }

    private sealed class FakeParam : DbParameter
    {
        [AllowNull]
        public override string ParameterName { get; set; } = string.Empty;
        [AllowNull]
        public override string SourceColumn { get; set; } = string.Empty;
        public override DbType DbType { get; set; }
        public override ParameterDirection Direction { get; set; } = ParameterDirection.Input;
        public override bool IsNullable { get; set; }
        public override int Size { get; set; }
        public override bool SourceColumnNullMapping { get; set; }
        public override object? Value { get; set; }
        public override void ResetDbType() { }
    }

    private sealed class FakeReader(object?[][] rows) : DbDataReader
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
