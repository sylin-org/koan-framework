using System.Text;
using Koan.Core.Concurrency;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core;
using Koan.Data.Core.Filtering;
using Koan.Data.Core.Model;
using Koan.Data.Core.Naming;
using Koan.Data.Core.Scope;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Linq;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Relational.Mapping;

/// <summary>One physical column slot in a compiled <see cref="CompiledWriteStatement"/>.</summary>
public sealed record CompiledColumnSlot(
    string ColumnName,
    string QuotedColumn,
    string ValueExpression,
    bool IsIdentity,
    bool IsStructuredRoot,
    MappingBindingPlan? ShadowBinding = null,
    string? ShadowManagedName = null,
    string? StoreType = null);

/// <summary>Precompiled insert/upsert/bulk SQL templates for one column write shape.</summary>
public sealed class CompiledWriteStatement
{
    internal CompiledWriteStatement(
        IReadOnlyList<CompiledColumnSlot> columns,
        IReadOnlyList<CompiledColumnSlot> identityColumns,
        IReadOnlyList<CompiledColumnSlot> valueColumns,
        string insertSql,
        string? insertReturningSql,
        string? upsertUnguardedSql,
        string? upsertConflictPrefixSql,
        string? upsertUpdateSetClause,
        string? bulkPrefixSql,
        string? bulkSuffixSql,
        string updateByIdSql,
        string updateByIdPrefixSql,
        string? bulkMergeOnClause = null,
        string? bulkMergeUpdateSet = null,
        string? bulkMergeInsertClause = null)
    {
        Columns = columns;
        IdentityColumns = identityColumns;
        ValueColumns = valueColumns;
        InsertSql = insertSql;
        InsertReturningSql = insertReturningSql;
        UpsertUnguardedSql = upsertUnguardedSql;
        UpsertConflictPrefixSql = upsertConflictPrefixSql;
        UpsertUpdateSetClause = upsertUpdateSetClause;
        BulkPrefixSql = bulkPrefixSql;
        BulkSuffixSql = bulkSuffixSql;
        UpdateByIdSql = updateByIdSql;
        UpdateByIdPrefixSql = updateByIdPrefixSql;
        BulkMergeOnClause = bulkMergeOnClause;
        BulkMergeUpdateSet = bulkMergeUpdateSet;
        BulkMergeInsertClause = bulkMergeInsertClause;
    }

    public IReadOnlyList<CompiledColumnSlot> Columns { get; }
    public IReadOnlyList<CompiledColumnSlot> IdentityColumns { get; }
    public IReadOnlyList<CompiledColumnSlot> ValueColumns { get; }
    public string InsertSql { get; }
    public string? InsertReturningSql { get; }
    public string? UpsertUnguardedSql { get; }
    public string? UpsertConflictPrefixSql { get; }
    public string? UpsertUpdateSetClause { get; }
    public string? BulkPrefixSql { get; }
    public string? BulkSuffixSql { get; }
    public string UpdateByIdSql { get; }
    public string UpdateByIdPrefixSql { get; }
    internal string? BulkMergeOnClause { get; }
    internal string? BulkMergeUpdateSet { get; }
    internal string? BulkMergeInsertClause { get; }

    internal string? BuildGuardedMergeSuffix(string guardSql)
    {
        if (BulkMergeOnClause is null || BulkMergeUpdateSet is null || BulkMergeInsertClause is null) return null;
        return $") AS \"__s\" ON ({BulkMergeOnClause}) WHEN MATCHED AND ({guardSql}) THEN UPDATE SET {BulkMergeUpdateSet} {BulkMergeInsertClause}";
    }

    /// <summary>Formats one multi-row VALUES tuple using <c>bulk_{rowIndex}_col{j}</c> parameter tokens.</summary>
    internal string FormatBulkRowTuple(int rowIndex, string prefix, IRelationalJsonPaths? jsonPaths)
    {
        var values = new string[Columns.Count];
        for (var j = 0; j < Columns.Count; j++)
        {
            var token = $"{prefix}bulk_{rowIndex}_{j}";
            values[j] = Columns[j].IsStructuredRoot && jsonPaths is not null
                ? jsonPaths.JsonParameterExpression(token)
                : token;
        }
        return "(" + string.Join(", ", values) + ")";
    }

    /// <summary>Formats one typed source-row <c>SELECT ... FROM RDB$DATABASE</c> for multi-row <c>MERGE INTO</c> batching.</summary>
    internal string FormatMergeRowSelect(
        int rowIndex,
        string prefix,
        bool includeAliases,
        IRelationalJsonPaths? jsonPaths,
        bool inlineTextBlobs = false)
    {
        var exprs = new string[Columns.Count];
        for (var j = 0; j < Columns.Count; j++)
        {
            var slot = Columns[j];
            var token = $"{prefix}bulk_{rowIndex}_{j}";
            var value = slot.IsStructuredRoot && jsonPaths is not null
                ? jsonPaths.JsonParameterExpression(token)
                : token;
            var storeType = inlineTextBlobs &&
                            slot.IsStructuredRoot &&
                            string.Equals(slot.StoreType, "BLOB SUB_TYPE TEXT", StringComparison.OrdinalIgnoreCase)
                ? "VARCHAR(8191)"
                : slot.StoreType;
            var cast = $"CAST({value} AS {storeType})";
            exprs[j] = includeAliases ? $"{cast} AS \"__c{j}\"" : cast;
        }
        return "SELECT " + string.Join(", ", exprs) + " FROM RDB$DATABASE";
    }
}

/// <summary>Cached SQL guard clause for conditional filters.</summary>
internal sealed record CompiledFilterGuard(
    string Sql,
    IReadOnlyList<CompiledFilterLeaf> Leaves);

internal sealed record CompiledFilterLeaf(
    FieldPath Path,
    FilterOperator Operator,
    bool IsNull,
    bool IsDocumentColumn,
    Type PhysicalType,
    bool HasCodec,
    MappingBindingPlan? Binding);

/// <summary>Cached <c>SET</c> template for <c>IPartialWrite.Patch</c>.</summary>
internal sealed record CompiledPatchSet(
    string SetSql,
    IReadOnlyList<CompiledPatchMember> Members);

internal sealed record CompiledPatchMember(
    string MemberName,
    bool SerializeAsJson,
    MappingBindingPlan? DirectBinding,
    bool IsColumnsLayout);

/// <summary>
/// Variant-level compiled relational plan attached to each variant's <c>AdapterNode.Slot</c> (Rel §8).
/// Holds qualified table name, schema plan (stamps &amp; index DDL), all fixed SQL statements, and bounded
/// memos for guarded writes and partial-write <c>SET</c> clauses.
/// </summary>
public sealed class RelationalRoutePlan<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private const int DefaultMemoCapacity = 256;

    internal RelationalRoutePlan(
        RelationalBindingPlan<TEntity, TKey> bindingPlan,
        RelationalBoundModel<TEntity, TKey> bound,
        ContainerName container,
        MappingPlan variantMapping,
        SqlName qualifiedTable,
        RelationalSchemaPlan schemaPlan,
        string selectList,
        string selectQualified,
        string stableOrder,
        string getByIdSql,
        string existsByIdSql,
        string deleteByIdSql,
        string deleteAllSql,
        string fastClearSql,
        string countAllSql,
        string identityPredicate,
        CompiledWriteStatement standardWrite,
        CompiledWriteStatement? generatedInsert)
    {
        BindingPlan = bindingPlan;
        Bound = bound;
        Container = container;
        Mapping = variantMapping;
        QualifiedTable = qualifiedTable;
        TableName = variantMapping.Container.Name;
        Target = $"{qualifiedTable.Quoted}/{variantMapping.Id}";
        SchemaPlan = schemaPlan;
        SelectList = selectList;
        SelectQualified = selectQualified;
        StableOrder = stableOrder;
        GetByIdSql = getByIdSql;
        ExistsByIdSql = existsByIdSql;
        DeleteByIdSql = deleteByIdSql;
        DeleteAllSql = deleteAllSql;
        FastClearSql = fastClearSql;
        CountAllSql = countAllSql;
        IdentityPredicate = identityPredicate;
        StandardWrite = standardWrite;
        GeneratedInsert = generatedInsert;

        FilterGuardMemo = new BoundedMemo<string, string>(
            DefaultMemoCapacity, comparer: StringComparer.Ordinal);
        PatchSetMemo = new BoundedMemo<string, CompiledPatchSet>(
            DefaultMemoCapacity, comparer: StringComparer.Ordinal);
    }

    public RelationalBindingPlan<TEntity, TKey> BindingPlan { get; }
    public RelationalBoundModel<TEntity, TKey> Bound { get; }
    public ContainerName Container { get; }
    public MappingPlan Mapping { get; }
    public SqlName QualifiedTable { get; }
    public string TableName { get; }
    public string Target { get; }
    public RelationalSchemaPlan SchemaPlan { get; }
    public string SelectList { get; }
    public string SelectQualified { get; }
    public string StableOrder { get; }
    public string GetByIdSql { get; }
    public string ExistsByIdSql { get; }
    public string DeleteByIdSql { get; }
    public string DeleteAllSql { get; }
    public string FastClearSql { get; }
    public string CountAllSql { get; }
    public string IdentityPredicate { get; }
    public CompiledWriteStatement StandardWrite { get; }
    public CompiledWriteStatement? GeneratedInsert { get; }

    internal BoundedMemo<string, string> FilterGuardMemo { get; }
    internal BoundedMemo<string, CompiledPatchSet> PatchSetMemo { get; }

    internal (string Sql, IReadOnlyList<object?> Values) TranslateGuard(
        Filter guard,
        int reservedParameters = 0,
        string? rowQualifier = null)
    {
        var qualifier = rowQualifier ?? QualifiedTable.Quoted;
        var (walked, spelling) = SqlFilterSpelling.Walk(
            guard,
            typeof(TEntity),
            (lowered, unmovable) => Bound.CreateFilterSpelling(qualifier, lowered, unmovable),
            reservedParameters);
        if (walked.Residual is not null)
            throw new NotSupportedException(
                $"Filter residual '{walked.Residual}' could not be pushed down to {BindingPlan.Dialect.ProviderName}.");
        if (walked.MatchesAll) return ("1=1", []);
        if (walked.MatchesNone) return ("1=0", []);

        var shapeKey = GuardShapeKey(guard, qualifier);
        if (shapeKey is not null)
        {
            var sql = walked.Node.Sql;
            // Keep translated guard SQL cached in the per-variant bounded memo (Rel §8).
            var cachedSql = FilterGuardMemo.Get(shapeKey, _ => sql);
            return (cachedSql, spelling.Parameters);
        }

        return (walked.Node.Sql, spelling.Parameters);
    }

    internal CompiledPatchSet GetOrCompilePatchSet(IReadOnlyDictionary<string, object?> members)
    {
        var memberKeys = members.Keys.OrderBy(static k => k, StringComparer.OrdinalIgnoreCase).ToArray();
        var bindsTypedScalars = BindingPlan.JsonPaths?.PatchBindsTypedScalars == true;
        var memoKey = bindsTypedScalars
            ? string.Join('\0', memberKeys.Select(k =>
                IsPatchJsonFragment(members[k]) ? $"J:{k}" : $"S:{k}"))
            : string.Join('\0', memberKeys);
        return PatchSetMemo.Get(memoKey, _ =>
        {
            var dialect = BindingPlan.Dialect;
            var jsonPaths = BindingPlan.JsonPaths
                ?? throw new NotSupportedException(
                    $"Provider '{dialect.ProviderName}' does not support partial JSON patching.");
            var prefix = dialect.ParameterPrefix();
            var compiledMembers = new List<CompiledPatchMember>(memberKeys.Length);
            var assignments = new List<string>();
            var paramIdx = 0;

            if (Bound.Columns is not null)
            {
                foreach (var key in memberKeys)
                {
                    if (Bound.Columns.RefuseMember(key) is { } claimed)
                        throw new NotSupportedException(claimed);

                    var binding = Mapping.Use(MappingPath.Of([key]), MappingConsumer.Patch).Bindings.Single();
                    if (!binding.PhysicalPath.IsNested)
                    {
                        var col = dialect.QuoteIdent(binding.PhysicalPath.Name);
                        var paramToken = $"{prefix}patch_{paramIdx++}";
                        var expr = Bound.IsStructuredRoot(binding.PhysicalPath.Name)
                            ? jsonPaths.JsonParameterExpression(paramToken)
                            : paramToken;
                        assignments.Add($"{col} = {expr}");
                        compiledMembers.Add(new CompiledPatchMember(
                            key,
                            SerializeAsJson: Bound.IsStructuredRoot(binding.PhysicalPath.Name),
                            DirectBinding: binding,
                            IsColumnsLayout: true));
                    }
                    else
                    {
                        var col = dialect.QuoteIdent(binding.PhysicalPath.Name);
                        var paramToken = $"{prefix}patch_{paramIdx++}";
                        var rawVal = members.FirstOrDefault(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)).Value;
                        var isJsonFragment = !bindsTypedScalars || IsPatchJsonFragment(rawVal);
                        var fieldName = StorageNameGenerator.IssueFieldName(string.Join('.', binding.PhysicalPath.Segments));
                        var expr = bindsTypedScalars
                            ? jsonPaths.Patch(new SqlOperand(col), fieldName, paramToken, isJsonFragment)
                            : jsonPaths.Patch(new SqlOperand(col), fieldName, paramToken);
                        assignments.Add($"{col} = {expr}");
                        compiledMembers.Add(new CompiledPatchMember(
                            key,
                            SerializeAsJson: isJsonFragment,
                            DirectBinding: binding,
                            IsColumnsLayout: true));
                    }
                }
            }
            else
            {
                var docBinding = Mapping.Bindings.FirstOrDefault(static b =>
                    b.Shape == MappingValueShape.Object && b.LogicalPath.IsRoot)
                    ?? throw new NotSupportedException(
                        $"Partial write on '{typeof(TEntity).Name}' requires a root object binding.");
                var rootCol = dialect.QuoteIdent(docBinding.PhysicalPath.Name);
                var currentExpr = rootCol;
                var descriptor = BindingPlan.Descriptor;

                for (var i = 0; i < memberKeys.Length; i++)
                {
                    var key = memberKeys[i];
                    var fieldPath = ResolveJsonMemberSegments(descriptor, key);
                    var paramToken = $"{prefix}patch_{paramIdx++}";
                    var rawVal = members.FirstOrDefault(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)).Value;
                    var isJsonFragment = !bindsTypedScalars || IsPatchJsonFragment(rawVal);
                    var fieldName = StorageNameGenerator.IssueFieldName(fieldPath);
                    currentExpr = bindsTypedScalars
                        ? jsonPaths.Patch(new SqlOperand(currentExpr), fieldName, paramToken, isJsonFragment)
                        : jsonPaths.Patch(new SqlOperand(currentExpr), fieldName, paramToken);
                    compiledMembers.Add(new CompiledPatchMember(
                        key,
                        SerializeAsJson: isJsonFragment,
                        DirectBinding: null,
                        IsColumnsLayout: false));
                }
                assignments.Add($"{rootCol} = {currentExpr}");
            }

            return new CompiledPatchSet(string.Join(", ", assignments), compiledMembers.AsReadOnly());
        });
    }

    private static bool IsPatchJsonFragment(object? rawVal) =>
        rawVal is not null && !IsPatchScalar(rawVal);

    private static bool IsPatchScalar(object value) => value is
        string or char or bool or
        byte or sbyte or short or ushort or int or uint or long or ulong or
        float or double or decimal or
        Guid or DateTime or DateTimeOffset or DateOnly or TimeOnly or TimeSpan or Enum;

    private static string ResolveJsonMemberSegments(EntityDescriptor descriptor, string rawPath)
    {
        var segments = rawPath.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0) return rawPath;
        var member = descriptor.Member(segments[0]);
        if (member is null) return rawPath;
        segments[0] = member.JsonName;
        return string.Join('.', segments);
    }

    private static string? GuardShapeKey(Filter filter, string qualifier)
    {
        var sb = new StringBuilder(64).Append(qualifier).Append('|');
        return AppendShape(filter, sb) ? sb.ToString() : null;
    }

    private static bool AppendShape(Filter filter, StringBuilder sb)
    {
        switch (filter)
        {
            case FieldFilter leaf:
                if (leaf.Operator is FilterOperator.In or FilterOperator.Nin or FilterOperator.Has
                    or FilterOperator.HasAny or FilterOperator.HasAll or FilterOperator.HasNone)
                    return false;
                var scalar = leaf.Value as FilterValue.Scalar;
                sb.Append(leaf.Field.ToString()).Append(':')
                    .Append((int)leaf.Operator).Append(':')
                    .Append(scalar?.Value is null ? '0' : '1');
                if (leaf.Operator == FilterOperator.StartsWith && scalar?.Value is string s)
                    sb.Append(':').Append(s.Length > 0 && char.ConvertToUtf32(s, s.Length - (char.IsLowSurrogate(s[^1]) ? 2 : 1)) < 0x10FFFF ? 'u' : 's');
                sb.Append(';');
                return true;
            case AllOf all:
                sb.Append("(&");
                foreach (var child in all.Operands)
                    if (!AppendShape(child, sb)) return false;
                sb.Append(')');
                return true;
            case AnyOf any:
                sb.Append("(|");
                foreach (var child in any.Operands)
                    if (!AppendShape(child, sb)) return false;
                sb.Append(')');
                return true;
            case Not not:
                sb.Append("(!");
                if (!AppendShape(not.Operand, sb)) return false;
                sb.Append(')');
                return true;
            default:
                return false;
        }
    }
}

/// <summary>
/// Compiles the fixed statements and column templates for a variant once per variant slot (Rel §5, §8).
/// </summary>
internal static class RelationalStatementCompiler
{
    internal static RelationalRoutePlan<TEntity, TKey> Compile<TEntity, TKey>(
        RelationalBindingPlan<TEntity, TKey> bindingPlan,
        RelationalBoundModel<TEntity, TKey> bound,
        ContainerName container,
        IRelationalSchemaOrchestrator orchestrator)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(bindingPlan);
        ArgumentNullException.ThrowIfNull(bound);
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(orchestrator);

        var dialect = bindingPlan.Dialect;
        var variantMapping = ResolveVariantMapping(bindingPlan, bound, container);
        var qualifier = ResolveQualifier(variantMapping, bindingPlan.BaseSchemaPolicy);
        var tableSql = string.Equals(variantMapping.Container.Name, container.Value, StringComparison.Ordinal)
            ? dialect.Quote(container)
            : new SqlName(dialect.QuoteIdent(variantMapping.Container.Name));
        var qualifiedTable = qualifier is null
            ? tableSql
            : new SqlName($"{dialect.QuoteIdent(qualifier)}.{tableSql.Quoted}");

        var schemaPolicy = bindingPlan.EffectiveSchemaPolicy(container);
        var schemaPlan = orchestrator.Plan(variantMapping, dialect, schemaPolicy);

        var inlineBlobs = dialect.Upsert == UpsertShape.UpdateOrInsertMatching;
        var selectList = string.Join(", ", bound.Roots.Select(r => FormatSelectRoot(r, null)));
        var selectQualified = string.Join(", ", bound.Roots.Select(r => FormatSelectRoot(r, qualifiedTable.Quoted)));

        string FormatSelectRoot(string root, string? qualifier)
        {
            var quoted = dialect.QuoteIdent(root);
            var expr = string.IsNullOrEmpty(qualifier) ? quoted : $"{qualifier}.{quoted}";
            if (!inlineBlobs || !bound.IsStructuredRoot(root)) return expr;
            var inlineAlias = dialect.QuoteIdent($"__koan_inline_{root}");
            return $"CASE WHEN CHAR_LENGTH({expr}) <= 8191 THEN CAST({expr} AS VARCHAR(8191)) END AS {inlineAlias}, " +
                   $"CASE WHEN CHAR_LENGTH({expr}) > 8191 THEN {expr} END AS {quoted}";
        }
        var stableOrder = "ORDER BY " + string.Join(", ", bound.IdentityRoots.Select(dialect.QuoteIdent));

        var prefix = dialect.ParameterPrefix();
        var identityPredicate = BuildKeyPredicate(bound.IdentityRoots, dialect, prefix, "k");

        var getByIdSql = dialect.LimitOne($"SELECT {selectList} FROM {qualifiedTable.Quoted} WHERE {identityPredicate}");
        var existsByIdSql = dialect.LimitOne($"SELECT 1 FROM {qualifiedTable.Quoted} WHERE {identityPredicate}");
        var deleteByIdSql = $"DELETE FROM {qualifiedTable.Quoted} WHERE {identityPredicate}";
        var deleteAllSql = $"DELETE FROM {qualifiedTable.Quoted}";
        var fastClearSql = dialect.FastClearSql(qualifiedTable.Quoted);
        var countAllSql = $"SELECT {dialect.CountExpression()} FROM {qualifiedTable.Quoted}";

        var storeTypes = dialect.Upsert == UpsertShape.UpdateOrInsertMatching
            ? schemaPlan.Table.Columns.ToDictionary(static col => col.Name, col => dialect.StoreType(col), StringComparer.Ordinal)
            : null;

        var standardWrite = CompileWriteStatement(
            bindingPlan, bound, variantMapping, qualifiedTable, dialect, prefix, includeIdentityInInsert: true, storeTypes);

        CompiledWriteStatement? generatedInsert = null;
        if (variantMapping.Identity.IsGenerated)
        {
            generatedInsert = CompileWriteStatement(
                bindingPlan, bound, variantMapping, qualifiedTable, dialect, prefix, includeIdentityInInsert: false, storeTypes);
        }

        return new RelationalRoutePlan<TEntity, TKey>(
            bindingPlan,
            bound,
            container,
            variantMapping,
            qualifiedTable,
            schemaPlan,
            selectList,
            selectQualified,
            stableOrder,
            getByIdSql,
            existsByIdSql,
            deleteByIdSql,
            deleteAllSql,
            fastClearSql,
            countAllSql,
            identityPredicate,
            standardWrite,
            generatedInsert);
    }

    private static MappingPlan ResolveVariantMapping<TEntity, TKey>(
        RelationalBindingPlan<TEntity, TKey> bindingPlan,
        RelationalBoundModel<TEntity, TKey> bound,
        ContainerName container)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        if (bindingPlan.DeclaredMapping is not null || bindingPlan.EffectiveLayout == StorageLayout.Columns)
            return bound.Mapping;

        if (string.Equals(bound.Mapping.Container.Name, container.Value, StringComparison.Ordinal))
            return bound.Mapping;

        return RelationalManagedMapping.Compile<TEntity>(
            bindingPlan.Binding.Source,
            bindingPlan.DefaultStorageAddress(container));
    }

    private static string? ResolveQualifier(MappingPlan mapping, RelationalSchemaPolicy policy)
    {
        if (mapping.Container.Namespace.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(policy.DefaultSchema) &&
                !string.Equals(policy.DefaultSchema, "main", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(policy.DefaultSchema, "public", StringComparison.OrdinalIgnoreCase))
                return policy.DefaultSchema;
            return null;
        }
        var ns = string.Join('.', mapping.Container.Namespace);
        if (string.Equals(ns, policy.DefaultSchema, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(ns, "main", StringComparison.OrdinalIgnoreCase))
            return null;
        return ns;
    }

    private static string BuildKeyPredicate(
        IReadOnlyList<string> identityRoots,
        IRelationalDialect dialect,
        string prefix,
        string paramPrefix)
    {
        var clauses = new string[identityRoots.Count];
        for (var i = 0; i < identityRoots.Count; i++)
            clauses[i] = $"{dialect.QuoteIdent(identityRoots[i])} = {prefix}{paramPrefix}{i}";
        return "(" + string.Join(" AND ", clauses) + ")";
    }

    private static CompiledWriteStatement CompileWriteStatement<TEntity, TKey>(
        RelationalBindingPlan<TEntity, TKey> bindingPlan,
        RelationalBoundModel<TEntity, TKey> bound,
        MappingPlan mapping,
        SqlName qualifiedTable,
        IRelationalDialect dialect,
        string prefix,
        bool includeIdentityInInsert,
        IReadOnlyDictionary<string, string>? storeTypes = null)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var jsonPaths = bindingPlan.JsonPaths;
        var identitySet = mapping.Identity.Parts.Select(static p => p.Id).ToHashSet(StringComparer.Ordinal);
        var writableBindings = mapping.Bindings
            .Where(static b => b.Descriptor.Direction != MappingDirection.ReadOnly)
            .ToArray();

        // Preserve canonical column order: identity columns first (if included), then value columns, plus RowConverter write columns.
        var orderedRoots = new List<(string Root, bool IsIdentity, List<MappingBindingPlan> Bindings)>();
        var seenRoots = new Dictionary<string, int>(StringComparer.Ordinal);

        void AddBindingGroup(MappingBindingPlan b, bool isId)
        {
            if (seenRoots.TryGetValue(b.PhysicalPath.Name, out var existingIndex))
            {
                orderedRoots[existingIndex].Bindings.Add(b);
                return;
            }
            seenRoots[b.PhysicalPath.Name] = orderedRoots.Count;
            orderedRoots.Add((b.PhysicalPath.Name, isId, [b]));
        }

        if (includeIdentityInInsert)
        {
            foreach (var part in mapping.Identity.Parts)
            {
                var idBinding = mapping.Bindings.Single(b => b.Id == part.Id);
                AddBindingGroup(idBinding, isId: true);
            }
        }

        foreach (var b in writableBindings)
        {
            if (identitySet.Contains(b.Id)) continue;
            AddBindingGroup(b, isId: false);
        }

        var rowWriteColumns = bound.RowTransform?.WriteColumns ?? Array.Empty<string>();
        foreach (var extra in rowWriteColumns)
        {
            if (!seenRoots.ContainsKey(extra))
            {
                seenRoots[extra] = orderedRoots.Count;
                orderedRoots.Add((extra, IsIdentity: false, []));
            }
        }

        var columns = new List<CompiledColumnSlot>(orderedRoots.Count);
        var identityCols = new List<CompiledColumnSlot>();
        var valueCols = new List<CompiledColumnSlot>();

        for (var i = 0; i < orderedRoots.Count; i++)
        {
            var (root, isId, _) = orderedRoots[i];
            var quoted = dialect.QuoteIdent(root);
            var isStructured = bound.IsStructuredRoot(root);
            var paramExpr = $"{prefix}c{i}";
            var valueExpr = isStructured && jsonPaths is not null
                ? jsonPaths.JsonParameterExpression(paramExpr)
                : paramExpr;
            var slot = new CompiledColumnSlot(
                root, quoted, valueExpr, isId, isStructured,
                StoreType: storeTypes is not null && storeTypes.TryGetValue(root, out var st) ? st : null);
            columns.Add(slot);
            if (isId) identityCols.Add(slot);
            else valueCols.Add(slot);
        }

        if (jsonPaths is { MaxDepth: 1 } && bound.RootObjectColumn is not null)
        {
            foreach (var name in bound.ScopeFieldNames)
            {
                if (seenRoots.ContainsKey(name)) continue;
                var slotIndex = columns.Count;
                seenRoots[name] = slotIndex;
                var slot = new CompiledColumnSlot(
                    name,
                    dialect.QuoteIdent(name),
                    $"{prefix}c{slotIndex}",
                    IsIdentity: false,
                    IsStructuredRoot: false,
                    ShadowManagedName: name,
                    StoreType: storeTypes is not null && storeTypes.TryGetValue(name, out var st) ? st : null);
                columns.Add(slot);
                valueCols.Add(slot);
            }

            foreach (var b in mapping.Bindings.Where(static binding =>
                         binding.PhysicalPath.IsNested &&
                         binding.PhysicalPath.Segments.Count == 1 &&
                         binding.Shape == MappingValueShape.Scalar))
            {
                var name = b.PhysicalPath.Segments[0];
                if (seenRoots.ContainsKey(name)) continue;
                var slotIndex = columns.Count;
                seenRoots[name] = slotIndex;
                var slot = new CompiledColumnSlot(
                    name,
                    dialect.QuoteIdent(name),
                    $"{prefix}c{slotIndex}",
                    IsIdentity: false,
                    IsStructuredRoot: false,
                    ShadowBinding: b,
                    StoreType: storeTypes is not null && storeTypes.TryGetValue(name, out var st) ? st : null);
                columns.Add(slot);
                valueCols.Add(slot);
            }
        }

        var colNames = string.Join(", ", columns.Select(static c => c.QuotedColumn));
        var colParams = string.Join(", ", columns.Select(static c => c.ValueExpression));
        var insertSql = $"INSERT INTO {qualifiedTable.Quoted} ({colNames}) VALUES ({colParams})";

        string? insertReturningSql = null;
        if (bound.IdentityRoots.Count == 1)
        {
            var retId = dialect.QuoteIdent(bound.IdentityRoots[0]);
            insertReturningSql = dialect.Return switch
            {
                ReturnShape.ReturningTail => $"{insertSql} RETURNING {retId}",
                ReturnShape.OutputBeforeValues =>
                    $"INSERT INTO {qualifiedTable.Quoted} ({colNames}) OUTPUT INSERTED.{retId} VALUES ({colParams})",
                ReturnShape.LastInsertId => $"{insertSql}; SELECT LAST_INSERT_ID()",
                _ => null
            };
        }

        string? upsertUnguardedSql = null;
        string? upsertConflictPrefixSql = null;
        string? upsertUpdateSetClause = null;
        string? bulkPrefixSql = null;
        string? bulkSuffixSql = null;
        string? bulkMergeOnClause = null;
        string? bulkMergeUpdateSet = null;
        string? bulkMergeInsertClause = null;

        if (includeIdentityInInsert)
        {
            var keyColsList = string.Join(", ", bound.IdentityRoots.Select(dialect.QuoteIdent));

            switch (dialect.Upsert)
            {
                case UpsertShape.OnConflict:
                {
                    var conflictAssignments = BuildConflictAssignments(
                        orderedRoots.Where(static r => !r.IsIdentity), qualifiedTable, dialect, jsonPaths);
                    upsertUpdateSetClause = conflictAssignments.Count == 0 ? null : string.Join(", ", conflictAssignments);
                    var conflictClause = upsertUpdateSetClause is null
                        ? $" ON CONFLICT ({keyColsList}) DO NOTHING"
                        : $" ON CONFLICT ({keyColsList}) DO UPDATE SET {upsertUpdateSetClause}";
                    upsertUnguardedSql = insertSql + conflictClause;
                    if (upsertUpdateSetClause is not null)
                        upsertConflictPrefixSql = insertSql + conflictClause + " WHERE ";
                    bulkPrefixSql = $"INSERT INTO {qualifiedTable.Quoted} ({colNames}) VALUES ";
                    bulkSuffixSql = conflictClause;
                    break;
                }
                case UpsertShape.OnDuplicateKey:
                {
                    var hasSecondaryUnique = bound.Mapping.Indexes.Any(static i => i.Unique && !i.Primary);
                    var hasNestedValues = orderedRoots.Any(static r => !r.IsIdentity && r.Bindings.Any(static b => b.PhysicalPath.IsNested));
                    if (hasSecondaryUnique || hasNestedValues)
                    {
                        upsertUnguardedSql = null;
                        bulkPrefixSql = null;
                        bulkSuffixSql = null;
                        break;
                    }
                    var dupClause = valueCols.Count == 0
                        ? $" ON DUPLICATE KEY UPDATE {identityCols[0].QuotedColumn} = {identityCols[0].QuotedColumn}"
                        : $" ON DUPLICATE KEY UPDATE {string.Join(", ", valueCols.Select(static c => $"{c.QuotedColumn} = VALUES({c.QuotedColumn})"))}";
                    upsertUnguardedSql = insertSql + dupClause;
                    bulkPrefixSql = $"INSERT INTO {qualifiedTable.Quoted} ({colNames}) VALUES ";
                    bulkSuffixSql = dupClause;
                    break;
                }
                case UpsertShape.UpdateOrInsertMatching:
                {
                    upsertUnguardedSql =
                        $"UPDATE OR INSERT INTO {qualifiedTable.Quoted} ({colNames}) VALUES ({colParams}) MATCHING ({keyColsList})";
                    if (identityCols.Count > 0 && columns.All(static c => !string.IsNullOrWhiteSpace(c.StoreType)))
                    {
                        var slotIndices = new Dictionary<string, int>(columns.Count, StringComparer.Ordinal);
                        for (var idx = 0; idx < columns.Count; idx++)
                            slotIndices[columns[idx].ColumnName] = idx;

                        bulkMergeOnClause = string.Join(
                            " AND ",
                            identityCols.Select(c => $"\"__t\".{c.QuotedColumn} = \"__s\".\"__c{slotIndices[c.ColumnName]}\""));
                        bulkMergeUpdateSet = valueCols.Count == 0
                            ? null
                            : string.Join(
                                ", ",
                                valueCols.Select(c => $"{c.QuotedColumn} = \"__s\".\"__c{slotIndices[c.ColumnName]}\""));
                        var matched = bulkMergeUpdateSet is null
                            ? string.Empty
                            : $" WHEN MATCHED THEN UPDATE SET {bulkMergeUpdateSet}";
                        var sourceCols = string.Join(
                            ", ",
                            columns.Select((_, idx) => $"\"__s\".\"__c{idx}\""));
                        bulkMergeInsertClause = $"WHEN NOT MATCHED THEN INSERT ({colNames}) VALUES ({sourceCols})";
                        bulkPrefixSql = $"MERGE INTO {qualifiedTable.Quoted} AS \"__t\" USING (";
                        bulkSuffixSql = $") AS \"__s\" ON ({bulkMergeOnClause}){matched} {bulkMergeInsertClause}";
                    }
                    break;
                }
                case UpsertShape.UpdateThenInsert:
                {
                    upsertUnguardedSql = null;
                    break;
                }
            }
        }

        // Compiled UPDATE SET ... WHERE <identity> for UpdateInPlace, ConditionalReplace, and UpdateThenInsert.
        var setParts = new List<string>(valueCols.Count);
        for (var i = 0; i < valueCols.Count; i++)
        {
            var slot = valueCols[i];
            var pToken = $"{prefix}u{i}";
            var expr = slot.IsStructuredRoot && jsonPaths is not null
                ? jsonPaths.JsonParameterExpression(pToken)
                : pToken;
            setParts.Add($"{slot.QuotedColumn} = {expr}");
        }
        var keyPred = BuildKeyPredicate(bound.IdentityRoots, dialect, prefix, "k");
        var updatePrefix = setParts.Count == 0
            ? string.Empty
            : $"UPDATE {qualifiedTable.Quoted} SET {string.Join(", ", setParts)} WHERE {keyPred}";

        return new CompiledWriteStatement(
            columns.AsReadOnly(),
            identityCols.AsReadOnly(),
            valueCols.AsReadOnly(),
            insertSql,
            insertReturningSql,
            upsertUnguardedSql,
            upsertConflictPrefixSql,
            upsertUpdateSetClause,
            bulkPrefixSql,
            bulkSuffixSql,
            updatePrefix,
            updatePrefix,
            bulkMergeOnClause,
            bulkMergeUpdateSet,
            bulkMergeInsertClause);
    }

    private static List<string> BuildConflictAssignments(
        IEnumerable<(string Root, bool IsIdentity, List<MappingBindingPlan> Bindings)> valueGroups,
        SqlName qualifiedTable,
        IRelationalDialect dialect,
        IRelationalJsonPaths? jsonPaths)
    {
        var assignments = new List<string>();
        foreach (var (root, _, bindings) in valueGroups)
        {
            var quoted = dialect.QuoteIdent(root);
            var nested = bindings.Where(static b => b.PhysicalPath.IsNested).ToArray();
            if (nested.Length == 0)
            {
                assignments.Add($"{quoted} = excluded.{quoted}");
                continue;
            }

            if (jsonPaths is null)
            {
                assignments.Add($"{quoted} = excluded.{quoted}");
                continue;
            }

            var expression = $"COALESCE({qualifiedTable.Quoted}.{quoted}, '{{}}')";
            var excludedOperand = new SqlOperand($"excluded.{quoted}");
            foreach (var item in nested)
            {
                expression = jsonPaths.PatchFromExcluded(
                    new SqlOperand(expression),
                    excludedOperand,
                    item.PhysicalPath);
            }
            assignments.Add($"{quoted} = {expression}");
        }
        return assignments;
    }
}
