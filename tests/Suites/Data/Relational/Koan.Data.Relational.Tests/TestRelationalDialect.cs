using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Relational.Tests;

internal class TestRelationalDialect(string providerName = "test", StoreProfile? store = null) : IRelationalDialect
{
    public string ProviderName => providerName;
    public StoreProfile Store { get; } = store ?? new StoreProfile();
    public SqlName Quote(ContainerName name) => new($"\"{name.Value}\"");
    public virtual SqlName Quote(ColumnName name) => new($"\"{name.Value}\"");
    public SqlName Quote(IndexName name) => new($"\"{name.Value}\"");
    public string Parameter(int ordinal) => $"@p{ordinal}";
    public virtual SelectShape Select => SelectShape.Limit;
    public virtual UpsertShape Upsert => UpsertShape.OnConflict;
    public ReturnShape Return => ReturnShape.ReturningTail;
    public bool OrdersNullsFirstAscending => false;
    public string EscapeLike(string fragment) => fragment;
    public string ReadOnlyBegin => "BEGIN";
    public virtual bool CanIndexKey(Type physicalType) => true;

    public virtual string StoreType(RelationalColumnDefinition column)
    {
        if (column.Shape == RelationalStorageShape.Structured) return "JSON";
        var value = Nullable.GetUnderlyingType(column.ClrType) ?? column.ClrType;
        if (value == typeof(bool)) return "BOOLEAN";
        if (value == typeof(byte) || value == typeof(sbyte) || value == typeof(short) || value == typeof(ushort) ||
            value == typeof(int) || value == typeof(uint) || value == typeof(long) || value == typeof(ulong) ||
            value == typeof(TimeSpan)) return "INTEGER";
        if (value == typeof(float) || value == typeof(double)) return "REAL";
        if (value == typeof(decimal)) return "DECIMAL";
        if (value == typeof(Guid)) return "UUID";
        if (value == typeof(DateOnly)) return "DATE";
        if (value == typeof(TimeOnly)) return "TIME";
        if (value == typeof(DateTime)) return "TIMESTAMP";
        if (value == typeof(DateTimeOffset)) return "TIMESTAMPTZ";
        if (value == typeof(byte[])) return "BLOB";
        return "TEXT";
    }

    public virtual RelationalColumnFamily FamilyOf(string nativeType)
    {
        if (string.IsNullOrWhiteSpace(nativeType)) return RelationalColumnFamily.Unknown;
        var token = nativeType.Trim().Split(['(', ' '], 2, StringSplitOptions.RemoveEmptyEntries)[0].ToUpperInvariant();
        return token switch
        {
            "JSON" or "JSONB" => RelationalColumnFamily.Json,
            "BOOLEAN" or "BOOL" => RelationalColumnFamily.Boolean,
            "INTEGER" or "INT" or "BIGINT" or "SMALLINT" => RelationalColumnFamily.Integer,
            "REAL" or "FLOAT" or "DOUBLE" => RelationalColumnFamily.Real,
            "DECIMAL" or "NUMERIC" => RelationalColumnFamily.Decimal,
            "UUID" => RelationalColumnFamily.Uuid,
            "DATE" => RelationalColumnFamily.Date,
            "TIME" => RelationalColumnFamily.Time,
            "TIMESTAMP" => RelationalColumnFamily.Timestamp,
            "TIMESTAMPTZ" => RelationalColumnFamily.TimestampTz,
            "BLOB" or "BYTEA" => RelationalColumnFamily.Binary,
            "TEXT" or "VARCHAR" or "CHAR" or "NVARCHAR" => RelationalColumnFamily.Text,
            _ => RelationalColumnFamily.Unknown
        };
    }
}

internal class TestJsonRelationalDialect(
    string providerName = "test",
    StoreProfile? store = null,
    int maxDepth = int.MaxValue,
    bool projectsScalarColumns = false,
    bool rewriteFreeIndexes = true,
    bool indexesManagedFields = false,
    bool? stampsProjections = null) : TestRelationalDialect(providerName, store), IRelationalJsonPaths
{
    public int MaxDepth => maxDepth;
    public bool ProjectsScalarColumns => projectsScalarColumns;
    public bool StampsProjections => stampsProjections ?? projectsScalarColumns;
    public bool RewriteFreeIndexes => rewriteFreeIndexes;
    public bool IndexesManagedFields => indexesManagedFields;

    public virtual string Read(PhysicalPath path, MappingValueShape shape, Type physicalType, string? rowQualifier = null) =>
        string.IsNullOrEmpty(rowQualifier) ? $"read({path})" : $"{rowQualifier}.read({path})";
    public virtual string JsonArrayContains(SqlOperand column, string parameter, Type elementType) => $"contains({column.Sql},{parameter})";
    public virtual string JsonArrayLength(SqlOperand column) => $"length({column.Sql})";
    public virtual string JsonArrayElementLike(SqlOperand column, string patternParameter, string literalParameter) =>
        $"elementlike({column.Sql},{patternParameter},{literalParameter})";
    public virtual string Patch(SqlOperand column, FieldName path, string parameter) => $"patch({column.Sql},{path.Value},{parameter})";
}
