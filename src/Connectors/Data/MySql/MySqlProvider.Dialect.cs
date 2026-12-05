using System.Data;
using System.Data.Common;
using System.Globalization;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.MySql.Infrastructure;
using Koan.Data.Connector.MySql.Runtime;
using Koan.Data.Core;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using MySqlConnector;

namespace Koan.Data.Connector.MySql;

public sealed partial class MySqlProvider :
    IRelationalDialect,
    IRelationalHoldLock,
    IRelationalSavepoints,
    IRelationalJsonPaths,
    IRelationalFastClear,
    IRelationalDatabaseCreation,
    IRelationalFullText
{
    private static readonly StoreProfile Profile = new(maxParameters: 10_000);

    public string ProviderName => Constants.Provider;
    public StoreProfile Store => Profile;

    public SqlName Quote(ContainerName name) => new(QuoteIdentifier(name.Value));
    public SqlName Quote(ColumnName name) => new(QuoteIdentifier(name.Value));
    public SqlName Quote(IndexName name) => new(QuoteIdentifier(name.Value));
    public string Parameter(int ordinal) => $"@p{ordinal}";
    public SelectShape Select => SelectShape.Limit;
    public UpsertShape Upsert => UpsertShape.OnDuplicateKey;
    public ReturnShape Return => ReturnShape.LastInsertId;
    public bool OrdersNullsFirstAscending => true;
    public string ReadOnlyBegin => "SET TRANSACTION READ ONLY";

    public string EscapeLike(string fragment) => fragment
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);

    public string StringMatch(SqlOperand column, FilterOperator op, string value, Func<object?, string> bind)
    {
        var escaped = EscapeLike(value);
        var pattern = op switch
        {
            FilterOperator.StartsWith => escaped + "%",
            FilterOperator.EndsWith => "%" + escaped,
            FilterOperator.Contains => "%" + escaped + "%",
            _ => throw new NotSupportedException($"Operator '{op}' is not a scalar string match.")
        };
        // Default MySQL SQL mode parses a single-quoted backslash as an escape character.
        return $"({column.Sql} LIKE {bind(pattern)} ESCAPE '\\\\')";
    }

    public string StoreType(RelationalColumnDefinition column) => StoreTypeFor(column);

    internal static string StoreTypeFor(RelationalColumnDefinition column, bool forceUniqueString = false)
    {
        if (column.Shape == RelationalStorageShape.Structured) return "json";
        var value = Nullable.GetUnderlyingType(column.ClrType) ?? column.ClrType;
        if (value.IsEnum) value = typeof(string);
        if (value == typeof(bool)) return "boolean";
        if (value == typeof(byte)) return "tinyint unsigned";
        if (value == typeof(sbyte)) return "tinyint";
        if (value == typeof(short)) return "smallint";
        if (value == typeof(ushort)) return "smallint unsigned";
        if (value == typeof(int)) return "int";
        if (value == typeof(uint)) return "int unsigned";
        if (value == typeof(long) || value == typeof(TimeSpan)) return "bigint";
        if (value == typeof(ulong)) return "bigint unsigned";
        if (value == typeof(float)) return "float";
        if (value == typeof(double)) return "double";
        if (value == typeof(decimal)) return "decimal(65,30)";
        if (value == typeof(Guid)) return "char(36)";
        if (value == typeof(DateTime)) return "datetime(6)";
        if (value == typeof(DateTimeOffset)) return "varchar(35)";
        if (value == typeof(DateOnly)) return "date";
        if (value == typeof(TimeOnly)) return "time(6)";
        if (value == typeof(byte[])) return "longblob";
        if (column.IsIdentity) return "varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin";
        if (column.IsProjected && forceUniqueString)
            return "varchar(512) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin";
        return "longtext";
    }

    public RelationalColumnFamily FamilyOf(string nativeType) =>
        ClassifyFamily(isJsonAlias: false, nativeType);

    internal static RelationalColumnFamily ClassifyFamily(bool isJsonAlias, string nativeType, string? dataType = null)
    {
        if (isJsonAlias) return RelationalColumnFamily.Json;
        if (string.IsNullOrWhiteSpace(nativeType)) return RelationalColumnFamily.Unknown;
        var trimmed = nativeType.Trim();
        var charsetAt = trimmed.IndexOf(" CHARACTER SET ", StringComparison.OrdinalIgnoreCase);
        var baseType = (charsetAt < 0 ? trimmed : trimmed[..charsetAt]).Trim();
        if (string.Equals(baseType, "tinyint(1)", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(baseType, "bit(1)", StringComparison.OrdinalIgnoreCase))
            return RelationalColumnFamily.Boolean;
        var token = (string.IsNullOrWhiteSpace(dataType) ? baseType : dataType.Trim())
            .Split(['(', ' '], 2, StringSplitOptions.RemoveEmptyEntries)[0]
            .ToLowerInvariant();
        return token switch
        {
            "json" => RelationalColumnFamily.Json,
            "varchar" or "char" or "text" or "tinytext" or "mediumtext" or "longtext" or "enum" or "set" =>
                RelationalColumnFamily.Text,
            "boolean" or "bool" => RelationalColumnFamily.Boolean,
            "bit" => RelationalColumnFamily.Binary,
            "tinyint" or "smallint" or "mediumint" or "int" or "integer" or "bigint" or "year" =>
                RelationalColumnFamily.Integer,
            "float" or "double" or "real" => RelationalColumnFamily.Real,
            "decimal" or "numeric" => RelationalColumnFamily.Decimal,
            "binary" or "varbinary" or "blob" or "tinyblob" or "mediumblob" or "longblob" =>
                RelationalColumnFamily.Binary,
            "uuid" => RelationalColumnFamily.Uuid,
            "date" => RelationalColumnFamily.Date,
            "time" => RelationalColumnFamily.Time,
            "datetime" or "timestamp" => RelationalColumnFamily.Timestamp,
            _ => RelationalColumnFamily.Unknown
        };
    }

    // IRelationalHoldLock
    public async ValueTask Acquire(DbConnection connection, string unitKey, TimeSpan timeout, CancellationToken ct = default)
    {
        var timeoutSec = Math.Max(0, (int)Math.Ceiling(timeout.TotalSeconds));
        await using var lockCommand = ((MySqlConnection)connection).CreateCommand();
        lockCommand.CommandText = "SELECT GET_LOCK(@key, @timeoutSec)";
        lockCommand.Parameters.AddWithValue("key", unitKey);
        lockCommand.Parameters.AddWithValue("timeoutSec", timeoutSec);
        var acquired = await lockCommand.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (acquired is null or DBNull || Convert.ToInt64(acquired, CultureInfo.InvariantCulture) != 1L)
            throw new TimeoutException($"Another held transaction kept the MySQL database for the wait timeout of {timeout}.");
    }

    // IRelationalSavepoints
    public string Save(string name) => $"SAVEPOINT {name}";
    public string RollbackTo(string name) => $"ROLLBACK TO SAVEPOINT {name}";
    public string? Release(string name) => $"RELEASE SAVEPOINT {name}";

    // IRelationalJsonPaths
    public int MaxDepth => int.MaxValue;
    public bool ProjectsScalarColumns => true;
    public bool StampsProjections => true;
    public bool RewriteFreeIndexes => true;

    public string Read(PhysicalPath path, MappingValueShape shape, Type physicalType, string? rowQualifier = null)
    {
        var quoted = QuoteIdentifier(path.Name);
        var root = string.IsNullOrEmpty(rowQualifier) ? quoted : $"{rowQualifier}.{quoted}";
        if (!path.IsNested) return root;
        var extracted = $"JSON_EXTRACT({root}, {RelationalJsonPath.Literal(path.Segments, backslashEscapes: true)})";
        if (shape == MappingValueShape.Object || IsCollection(physicalType)) return extracted;
        return Cast(Unquote(extracted), physicalType);
    }

    public string JsonArrayContains(SqlOperand column, string parameter, Type elementType) =>
        $"COALESCE(JSON_CONTAINS({column.Sql}, JSON_ARRAY({parameter})), 0)";

    public string JsonArrayLength(SqlOperand column) => $"COALESCE(JSON_LENGTH({column.Sql}), 0)";

    public string JsonArrayElementLike(SqlOperand column, string patternParameter, string literalParameter) =>
        $"(JSON_SEARCH({column.Sql}, 'one', {patternParameter}) IS NOT NULL)";

    public string? JsonArrayOrderTerm(
        SqlOperand arraySql,
        IReadOnlyList<string> elementSegments,
        bool max,
        bool descending,
        Type elementValueType)
    {
        var value = Cast(
            Unquote($"JSON_EXTRACT(koan_element.koan_value, {RelationalJsonPath.Literal(elementSegments, backslashEscapes: true)})"),
            elementValueType);
        if ((Nullable.GetUnderlyingType(elementValueType) ?? elementValueType).IsEnum)
            value = RelationalEnumOrder.Rank(value, elementValueType);
        var array = $"CASE WHEN JSON_TYPE({arraySql.Sql}) = 'ARRAY' THEN {arraySql.Sql} ELSE JSON_ARRAY() END";
        var aggregate = $"(SELECT {(max ? "MAX" : "MIN")}({value}) " +
                        $"FROM JSON_TABLE({array}, '$[*]' COLUMNS (koan_value JSON PATH '$')) AS koan_element)";
        return descending ? $"{aggregate} DESC" : $"{aggregate} ASC";
    }

    public string Patch(SqlOperand column, FieldName path, string parameter) =>
        $"JSON_SET(COALESCE({column.Sql}, JSON_OBJECT()), {RelationalJsonPath.Literal(path.Value.Split('.', StringSplitOptions.RemoveEmptyEntries), backslashEscapes: true)}, CAST({parameter} AS JSON))";

    // IRelationalFastClear
    public SqlStatement Clear(ContainerName table) => new($"TRUNCATE TABLE {QuoteIdentifier(table.Value)}");

    // IRelationalDatabaseCreation
    public async Task CreateDatabase(string connectionString, CancellationToken ct = default)
    {
        var builder = new MySqlConnectionStringBuilder(connectionString);
        var database = builder.Database;
        builder.Database = null;
        await using var maintenance = new MySqlConnection(builder.ConnectionString);
        await maintenance.OpenAsync(ct).ConfigureAwait(false);
        await using var create = new MySqlCommand(
            $"CREATE DATABASE IF NOT EXISTS {QuoteIdentifier(database)}", maintenance);
        await create.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // IRelationalFullText
    public bool HasNativeSnippet => false;

    public string BuildSearchSql<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalLexicalDefinition lexical,
        LexicalQuery query,
        string? whereSql,
        SqlParameters parameters,
        IRelationalDialect dialect)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var column = QuoteIdentifier(MySqlLexical.ColumnName);
        var select = $"SELECT {plan.Select}, MATCH ({column}) AGAINST (@koan_match IN BOOLEAN MODE) AS koan_score";
        if (query.Snippet is not null)
            select += ", NULL AS koan_snippet";
        parameters.Add("koan_match", MySqlLexical.Match(query));
        return $"{select} FROM {plan.QualifiedTable} " +
               $"WHERE MATCH ({column}) AGAINST (@koan_match IN BOOLEAN MODE)" +
               (whereSql is null ? string.Empty : $" AND ({whereSql})") +
               $" ORDER BY koan_score DESC, {string.Join(", ", plan.IdentityRoots.Select(QuoteIdentifier))}" +
               $" LIMIT {query.Limit} OFFSET {query.Offset}";
    }

    public string? BuildRebuildSql<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalLexicalDefinition lexical)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull => null;

    public string? BuildIndexedCountSql<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalLexicalDefinition lexical)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull => null;

    public bool ShouldRetry(Exception exception, int attempt) => false;

    public string FormatMissingIndexError(
        Type entityType,
        string source,
        string provider,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical) =>
        $"{entityType.Name} declares [Searchable] properties, but route '{source}' on provider " +
        $"'{provider}' does not hold its lexical index '{lexical.Name}' (the generated column " +
        $"'{MySqlLexical.ColumnName}' and the FULLTEXT index '{MySqlLexical.IndexName(table)}'). Allow DDL on the route " +
        $"({Constants.Configuration.Section}:DdlPolicy=AutoCreate) so the next use creates them, or create " +
        "the column and the index yourself.";

    internal static string QuoteIdentifier(string identifier) =>
        $"`{identifier.Replace("`", "``", StringComparison.Ordinal)}`";

    private static string Unquote(string extracted) =>
        $"CASE WHEN JSON_TYPE({extracted}) = 'NULL' THEN NULL ELSE JSON_UNQUOTE({extracted}) END";

    private static string Cast(string expression, Type type)
    {
        var value = Nullable.GetUnderlyingType(type) ?? type;
        if (value.IsEnum) value = typeof(string);
        if (value == typeof(bool))
            return $"CASE LOWER({expression}) WHEN 'true' THEN 1 WHEN 'false' THEN 0 ELSE CAST({expression} AS UNSIGNED) END";
        if (value == typeof(byte) || value == typeof(ushort) ||
            value == typeof(uint) || value == typeof(ulong)) return $"CAST({expression} AS UNSIGNED)";
        if (value == typeof(sbyte) || value == typeof(short) || value == typeof(int) ||
            value == typeof(long) || value == typeof(TimeSpan)) return $"CAST({expression} AS SIGNED)";
        if (value == typeof(float) || value == typeof(double) || value == typeof(decimal))
            return $"CAST({expression} AS DECIMAL(65, 30))";
        return expression;
    }

    private static bool IsCollection(Type type) =>
        type != typeof(string) && type != typeof(byte[]) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type);
}
