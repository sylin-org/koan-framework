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
    public SqlName Quote(ColumnName name) => new($"\"{name.Value}\"");
    public SqlName Quote(IndexName name) => new($"\"{name.Value}\"");
    public string Parameter(int ordinal) => $"@p{ordinal}";
    public SelectShape Select => SelectShape.Limit;
    public UpsertShape Upsert => UpsertShape.OnConflict;
    public ReturnShape Return => ReturnShape.ReturningTail;
    public bool OrdersNullsFirstAscending => false;
    public string EscapeLike(string fragment) => fragment;
    public string ReadOnlyBegin => "BEGIN";
    public virtual bool CanIndexKey(Type physicalType) => true;
    public string StoreType(RelationalColumnDefinition column) => "TEXT";
    public RelationalColumnFamily FamilyOf(string nativeType) => default;
}

internal class TestJsonRelationalDialect(
    string providerName = "test",
    StoreProfile? store = null,
    int maxDepth = int.MaxValue,
    bool projectsScalarColumns = false,
    bool rewriteFreeIndexes = true,
    bool indexesManagedFields = false) : TestRelationalDialect(providerName, store), IRelationalJsonPaths
{
    public int MaxDepth => maxDepth;
    public bool ProjectsScalarColumns => projectsScalarColumns;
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
