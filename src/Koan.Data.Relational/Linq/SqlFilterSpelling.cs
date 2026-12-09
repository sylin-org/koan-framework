using System.Globalization;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Filtering;
using Koan.Data.Relational.Mapping;

namespace Koan.Data.Relational.Linq;

/// <summary>
/// Adapter spelling for data's <c>FilterWalker</c> (Rel §5, DATA-XXXX): emits parameterized
/// <see cref="SqlFragment"/> predicates for a relational provider while leaving tree traversal,
/// empty-group folding, null-splitting on <c>In</c>/<c>Nin</c>, and operand value conversion to
/// <c>FilterWalker</c>.
/// </summary>
public sealed class SqlFilterSpelling : IFilterSpelling<SqlFragment>
{
    private readonly IRelationalDialect _dialect;
    private readonly IRelationalJsonPaths? _json;
    private readonly IRelationalSetParameter? _setParameter;
    private readonly MappingPlan _mapping;
    private readonly Func<ResolvedField, string?, string>? _managedResolver;
    private readonly Func<object?, object?> _encodeColumn;
    private readonly RelationalColumnsBinding? _columns;
    private readonly string? _rowQualifier;
    private readonly List<object?> _parameters = [];
    private readonly List<SetLowering> _sets = [];
    private readonly IReadOnlySet<int>? _loweredSetOrdinals;
    private readonly HashSet<int> _unmovable;
    private readonly int? _maxParameters;

    /// <summary>Creates a relational spelling over a compiled mapping plan.</summary>
    public SqlFilterSpelling(
        IRelationalDialect dialect,
        MappingPlan mapping,
        Func<ResolvedField, string?, string>? managedResolver = null,
        Func<object?, object?>? encodeColumn = null,
        string? rowQualifier = null)
        : this(dialect, mapping, managedResolver, encodeColumn, columns: null, rowQualifier, loweredSetOrdinals: null, unmovable: null)
    {
    }

    internal SqlFilterSpelling(
        IRelationalDialect dialect,
        MappingPlan mapping,
        Func<ResolvedField, string?, string>? managedResolver,
        Func<object?, object?>? encodeColumn,
        RelationalColumnsBinding? columns,
        string? rowQualifier,
        IReadOnlySet<int>? loweredSetOrdinals = null,
        HashSet<int>? unmovable = null,
        int? maxParameters = null)
    {
        _dialect = dialect ?? throw new ArgumentNullException(nameof(dialect));
        _json = dialect as IRelationalJsonPaths;
        _setParameter = dialect as IRelationalSetParameter;
        _mapping = mapping ?? throw new ArgumentNullException(nameof(mapping));
        _managedResolver = managedResolver;
        _encodeColumn = encodeColumn ?? (static value => value);
        _columns = columns;
        _rowQualifier = rowQualifier;
        _loweredSetOrdinals = loweredSetOrdinals;
        _unmovable = unmovable ?? [];
        _maxParameters = maxParameters ?? dialect.Store.MaxParameters;

        var support = RelationalDialectExtensions.FilterSupportOf(dialect, _maxParameters);
        Support = columns is not null
            ? support with
            {
                NestedPaths = false,
                CollectionOperators = RelationalDialectExtensions.CollectionOps
            }
            : support;
    }

    /// <summary>
    /// Walks <paramref name="filter"/> and, when <see cref="IRelationalSetParameter.PreferInlineSetsUntilLimit"/> is true
    /// and the statement exceeds <see cref="StoreProfile.MaxParameters"/>, re-walks after lowering only the largest movable
    /// <c>In</c>/<c>Nin</c> sets needed to fit within the parameter bound (DATA-0162).
    /// </summary>
    internal static (FilterWalkResult<SqlFragment> Walked, SqlFilterSpelling Spelling) Walk(
        Filter filter,
        Type entityType,
        Func<IReadOnlySet<int>?, HashSet<int>?, SqlFilterSpelling> createSpelling,
        int reservedParameters = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(reservedParameters);
        var unmovable = new HashSet<int>();
        HashSet<int>? lowered = null;

        while (true)
        {
            var spelling = createSpelling(lowered, unmovable);
            var walked = FilterWalker.Walk(filter, spelling, entityType);
            if (walked.Residual is not null)
                return (walked, spelling);

            var maxParams = spelling._maxParameters ?? int.MaxValue;
            var bound = maxParams == int.MaxValue
                ? int.MaxValue
                : Math.Max(0, maxParams - reservedParameters);

            if (spelling._parameters.Count <= bound || spelling._setParameter?.PreferInlineSetsUntilLimit != true)
            {
                spelling.VerifyParameterLimit(reservedParameters);
                return (walked, spelling);
            }

            var projected = spelling._parameters.Count;
            var added = false;
            foreach (var candidate in spelling._sets
                .Where(static s => !s.IsCollection && s.PerMember && s.Members > 1)
                .OrderByDescending(static s => s.Members)
                .ThenBy(static s => s.Ordinal))
            {
                if (projected <= bound) break;
                if (unmovable.Contains(candidate.Ordinal)) continue;
                lowered ??= [];
                if (!lowered.Add(candidate.Ordinal)) continue;
                projected -= candidate.Members - 1;
                added = true;
            }

            if (!added)
            {
                spelling.VerifyParameterLimit(reservedParameters);
                return (walked, spelling);
            }
        }
    }

    /// <inheritdoc />
    public FilterSupport Support { get; }

    /// <summary>Ordered parameter values bound while spelling the walked filter.</summary>
    public IReadOnlyList<object?> Parameters => _parameters;

    /// <summary>
    /// Verifies that the spelled statement stays within <see cref="StoreProfile.MaxParameters"/>
    /// minus <paramref name="reservedParameters"/> (DATA-0162).
    /// </summary>
    public void VerifyParameterLimit(int reservedParameters = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(reservedParameters);
        var maxParams = _maxParameters ?? int.MaxValue;
        var bound = maxParams == int.MaxValue
            ? int.MaxValue
            : Math.Max(0, maxParams - reservedParameters);
        if (_parameters.Count <= bound) return;

        var stuck = _sets.Where(static set => set.PerMember).ToList();
        throw new NotSupportedException(
            $"This filter binds {_parameters.Count} parameters, more than the {bound} its statement may bind on " +
            $"this store ({maxParams} less {reservedParameters} the statement binds itself), and " +
            "nothing more of it can bind as one value here: " +
            (stuck.Count == 0
                ? "every list already does, and the rest are plain comparisons"
                : string.Join("; ", stuck.Select(static set =>
                    $"a list of {set.Members} {set.MemberTypes} members binds only one parameter per member here"))) +
            ". Filter in smaller parts (DATA-0162).");
    }

    public SqlFragment And(IReadOnlyList<SqlFragment> operands) => Combine(operands, "AND", "1=1");

    public SqlFragment Or(IReadOnlyList<SqlFragment> operands) => Combine(operands, "OR", "1=0");

    /// <summary>
    /// Two-valued SQL negation: folds SQL <c>UNKNOWN</c> to false via <c>CASE</c> before negating so
    /// predicates over missing or null fields match <c>InMemoryFilterEvaluator</c> (NK-020).
    /// </summary>
    public SqlFragment Not(SqlFragment operand) => new($"(CASE WHEN {operand.Sql} THEN 1 ELSE 0 END = 0)");

    public SqlFragment Eq(FilterField field, object? value, bool ignoreCase)
    {
        var (column, mapped, nestedScalarType) = ResolveColumn(field, FilterOperator.Eq, comparesWithNull: value is null);
        return value is null
            ? new($"({column} IS NULL)")
            : new($"({column} = {AddParam(value, mapped, nestedScalarType)})");
    }

    public SqlFragment Ne(FilterField field, object? value, bool ignoreCase)
    {
        var (column, mapped, nestedScalarType) = ResolveColumn(field, FilterOperator.Ne, comparesWithNull: value is null);
        // The oracle's Ne is !Eq: Ne null -> IS NOT NULL; Ne v matches NULL or missing rows too.
        return value is null
            ? new($"({column} IS NOT NULL)")
            : new($"({column} IS NULL OR {column} <> {AddParam(value, mapped, nestedScalarType)})");
    }

    public SqlFragment Gt(FilterField field, object? value) => Compare(field, FilterOperator.Gt, ">", value);

    public SqlFragment Gte(FilterField field, object? value) => Compare(field, FilterOperator.Gte, ">=", value);

    public SqlFragment Lt(FilterField field, object? value) => Compare(field, FilterOperator.Lt, "<", value);

    public SqlFragment Lte(FilterField field, object? value) => Compare(field, FilterOperator.Lte, "<=", value);

    public SqlFragment StartsWith(FilterField field, string value, bool ignoreCase) => StringMatch(field, FilterOperator.StartsWith, value);

    public SqlFragment EndsWith(FilterField field, string value, bool ignoreCase) => StringMatch(field, FilterOperator.EndsWith, value);

    public SqlFragment Contains(FilterField field, string value, bool ignoreCase) => StringMatch(field, FilterOperator.Contains, value);

    public SqlFragment Exists(FilterField field, bool exists)
    {
        var (column, _, _) = ResolveColumn(field, FilterOperator.Exists);
        return exists ? new($"({column} IS NOT NULL)") : new($"({column} IS NULL)");
    }

    public SqlFragment In(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
    {
        var (column, mapped, nestedScalarType) = ResolveColumn(field, FilterOperator.In);
        if (values.Count == 0) return new("1=0");
        var encoded = values.Select(value => Encode(value, mapped, nestedScalarType)).ToArray();
        return new($"({Membership(column, encoded, negate: false)})");
    }

    public SqlFragment Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
    {
        var (column, mapped, nestedScalarType) = ResolveColumn(field, FilterOperator.Nin);
        if (values.Count == 0) return new("1=1");
        var encoded = values.Select(value => Encode(value, mapped, nestedScalarType)).ToArray();
        // When null was NOT in the exclusion set (or FilterWalker splits null out into an explicit IS NOT NULL
        // conjunct), non-matching includes NULL rows; FilterWalker's IS NOT NULL conjunct excludes them when needed.
        return new($"({column} IS NULL OR {Membership(column, encoded, negate: true)})");
    }

    public SqlFragment Has(FilterField field, object? value, bool ignoreCase)
    {
        var json = RequireJsonPaths();
        var (column, elementType) = ResolveCollectionColumn(field, FilterOperator.Has);
        var single = ElementComparand(value, elementType);
        return new(json.JsonArrayContains(new SqlOperand(column), AddParam(single), elementType));
    }

    public SqlFragment HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        var (column, elementType) = ResolveCollectionColumn(field, FilterOperator.HasAny);
        var members = values.Select(v => ElementComparand(v, elementType)).ToArray();
        if (members.Length == 0) return new("1=0");
        return new(CollectionSet(column, members, elementType, SetMatch.Any, preds => Disjoin(preds, "1=0")));
    }

    public SqlFragment HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        var (column, elementType) = ResolveCollectionColumn(field, FilterOperator.HasAll);
        var members = values.Select(v => ElementComparand(v, elementType)).ToArray();
        if (members.Length == 0) return new("1=1");
        return new(CollectionSet(column, members, elementType, SetMatch.All, preds => Conjoin(preds, "1=1")));
    }

    public SqlFragment HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        var (column, elementType) = ResolveCollectionColumn(field, FilterOperator.HasNone);
        var members = values.Select(v => ElementComparand(v, elementType)).ToArray();
        if (members.Length == 0) return new("1=1");
        return new(CollectionSet(column, members, elementType, SetMatch.None, preds => $"(NOT {Disjoin(preds, "1=0")})"));
    }

    public SqlFragment Size(FilterField field, int size)
    {
        var json = RequireJsonPaths();
        var (column, _) = ResolveCollectionColumn(field, FilterOperator.Size);
        return new($"({json.JsonArrayLength(new SqlOperand(column))} = {AddParam(size)})");
    }

    public SqlFragment HasContains(FilterField field, string value, bool ignoreCase)
    {
        var json = RequireJsonPaths();
        var (column, _) = ResolveCollectionColumn(field, FilterOperator.HasContains);
        var pattern = "%" + _dialect.EscapeLike(value) + "%";
        return new(json.JsonArrayElementLike(new SqlOperand(column), AddParam(pattern), AddParam(value)));
    }

    private SqlFragment Compare(FilterField field, FilterOperator op, string sqlOp, object? value)
    {
        var (column, mapped, nestedScalarType) = ResolveColumn(field, op, comparesWithNull: value is null);
        if (value is null) return new("1=0");
        if (value is Enum enumeration && mapped?.Descriptor.Codec is null)
        {
            _ = EnumStorageEncoding.Format(enumeration);
            return new($"({RelationalEnumOrder.Rank(column, enumeration.GetType())} {sqlOp} {AddParam(Convert.ToDecimal(enumeration, CultureInfo.InvariantCulture))})");
        }
        return new($"({column} {sqlOp} {AddParam(value, mapped, nestedScalarType)})");
    }

    private SqlFragment StringMatch(FilterField field, FilterOperator op, string value)
    {
        var (column, mapped, nestedScalarType) = ResolveColumn(field, op);
        return new(_dialect.StringMatch(new SqlOperand(column), op, value, v => AddParam(v, mapped, nestedScalarType)));
    }

    private (string Column, MappingBindingPlan? Mapped, Type? NestedScalarType) ResolveColumn(
        FilterField field,
        FilterOperator op,
        bool comparesWithNull = false)
    {
        var resolved = FieldPathResolver.Resolve(_mapping.EntityType, field.Path);
        var logicalPath = resolved.CanonicalPath ?? field.Path;
        if (resolved.IsManaged)
        {
            var column = _managedResolver?.Invoke(resolved, _rowQualifier)
                ?? throw new MappingValueException(
                    _mapping.Id,
                    resolved.StorageName ?? field.Path.ToString(),
                    "This relational mapping has no physical binding for framework-managed fields.");
            return (column, null, null);
        }

        if (_columns?.RefuseField(logicalPath) is { } claimed)
            throw new NotSupportedException(claimed);

        if (TryUseMapping(logicalPath, out var use))
        {
            var mapped = use.Bindings.Single();
            if (_columns?.RefuseOperator(mapped, op, comparesWithNull) is { } refusal)
                throw new NotSupportedException(refusal);
            var column = RelationalMappingReads.ReadWithAliases(_dialect, _mapping.EntityType, mapped, _rowQualifier);
            if (mapped is { PhysicalPath.IsNested: true, Shape: MappingValueShape.Scalar })
            {
                column = _json?.DocumentOperand(column, mapped.PhysicalType) ?? column;
                return (column, mapped, mapped.PhysicalType);
            }
            return (column, mapped, null);
        }

        if (_columns is null &&
            resolved.DynamicSegments is not null &&
            FindRootObjectBinding() is { } rootObject)
        {
            var physicalPath = new PhysicalPath(
                rootObject.PhysicalPath.Name,
                [.. rootObject.PhysicalPath.Segments, .. logicalPath.Segments]);
            var shape = resolved.TargetsCollection ? MappingValueShape.Object : MappingValueShape.Scalar;
            var physicalType = resolved.TargetsCollection ? resolved.LeafType : resolved.ComparableType;
            var column = RelationalMappingReads.ReadWithAliases(
                _dialect,
                _mapping.EntityType,
                physicalPath,
                shape,
                physicalType,
                logicalPath.Segments.Count > 0 ? logicalPath.Segments[0] : null,
                _rowQualifier);
            if (shape == MappingValueShape.Scalar)
            {
                column = _json?.DocumentOperand(column, physicalType) ?? column;
                return (column, null, physicalType);
            }
            return (column, null, null);
        }

        _mapping.Use(logicalPath, MappingConsumer.Filter);
        return (string.Empty, null, null);
    }

    private (string Column, Type ElementType) ResolveCollectionColumn(FilterField field, FilterOperator op)
    {
        var resolved = FieldPathResolver.Resolve(_mapping.EntityType, field.Path);
        var (column, _, _) = ResolveColumn(field, op);
        return (column, resolved.ComparableType);
    }

    private bool TryUseMapping(FieldPath logicalPath, out MappingUsePlan use)
    {
        try
        {
            use = _mapping.Use(logicalPath, MappingConsumer.Filter);
            return true;
        }
        catch (MappingValueException)
        {
            use = null!;
            return false;
        }
    }

    private MappingBindingPlan? FindRootObjectBinding() =>
        _mapping.Bindings.SingleOrDefault(static b =>
            b.Descriptor.Authority == MappingAuthority.Canonical &&
            b.Shape == MappingValueShape.Object &&
            b.LogicalPath.IsRoot);

    private string Membership(string column, IReadOnlyList<object?> encoded, bool negate)
    {
        var ordinal = _sets.Count;
        var trySetParam = _setParameter is not null
            && !_unmovable.Contains(ordinal)
            && (!_setParameter.PreferInlineSetsUntilLimit || (_loweredSetOrdinals is not null && _loweredSetOrdinals.Contains(ordinal)));
        if (trySetParam)
        {
            if (_setParameter!.MemberOf(new SqlOperand(column), encoded, negate, Bind) is { } set)
            {
                _sets.Add(new SetLowering(ordinal, encoded.Count, PerMember: false, IsCollection: false, MemberTypes(encoded)));
                return set;
            }
            _unmovable.Add(ordinal);
        }
        _sets.Add(new SetLowering(ordinal, encoded.Count, PerMember: true, IsCollection: false, MemberTypes(encoded)));
        var keyword = negate ? "NOT IN" : "IN";
        return $"{column} {keyword} ({string.Join(", ", encoded.Select(Bind))})";
    }

    private string CollectionSet(
        string column,
        IReadOnlyList<object?> encoded,
        Type elementType,
        SetMatch match,
        Func<List<string>, string> perMember)
    {
        var json = RequireJsonPaths();
        var ordinal = _sets.Count;
        if (_setParameter is not null && !_unmovable.Contains(ordinal))
        {
            if (_setParameter.CollectionMemberOf(new SqlOperand(column), encoded, match, elementType, Bind) is { } set)
            {
                _sets.Add(new SetLowering(ordinal, encoded.Count, PerMember: false, IsCollection: true, MemberTypes(encoded)));
                return set;
            }
            _unmovable.Add(ordinal);
        }
        _sets.Add(new SetLowering(ordinal, encoded.Count, PerMember: true, IsCollection: true, MemberTypes(encoded)));
        return perMember(encoded.Select(member => json.JsonArrayContains(new SqlOperand(column), Bind(member), elementType)).ToList());
    }

    private object? ElementComparand(object? value, Type elementType) =>
        RequireJsonPaths().JsonArrayComparand(ComparableScalarEncoding.EncodeComparand(value), elementType);

    private IRelationalJsonPaths RequireJsonPaths() =>
        _json ?? throw new NotSupportedException(
            $"Provider '{_dialect.ProviderName}' does not implement {nameof(IRelationalJsonPaths)} for collection filters.");

    private static string MemberTypes(IReadOnlyList<object?> encoded) =>
        string.Join("/", encoded.Select(static member => member?.GetType().Name ?? "null").Distinct().Take(3));

    private static SqlFragment Combine(IReadOnlyList<SqlFragment> operands, string op, string emptyResult) => operands.Count switch
    {
        0 => new(emptyResult),
        1 => operands[0],
        _ => new("(" + string.Join($" {op} ", operands.Select(static o => o.Sql)) + ")")
    };

    private static string Disjoin(List<string> preds, string emptyResult) =>
        preds.Count == 0 ? emptyResult : preds.Count == 1 ? preds[0] : "(" + string.Join(" OR ", preds) + ")";

    private static string Conjoin(List<string> preds, string emptyResult) =>
        preds.Count == 0 ? emptyResult : preds.Count == 1 ? preds[0] : "(" + string.Join(" AND ", preds) + ")";

    private string AddParam(object? value, MappingBindingPlan? mapped = null, Type? nestedScalarType = null) =>
        Bind(Encode(value, mapped, nestedScalarType));

    private string Bind(object? encoded)
    {
        var idx = _parameters.Count;
        _parameters.Add(encoded);
        return _dialect.Parameter(idx);
    }

    private object? Encode(object? value, MappingBindingPlan? mapped, Type? nestedScalarType = null)
    {
        var encoded = mapped is null ? value : mapped.Encode(value);
        if (mapped is { PhysicalPath.IsNested: false, Shape: MappingValueShape.Scalar })
            return _encodeColumn(encoded);
        if (nestedScalarType is not null && _json is not null)
            return _json.DocumentComparand(ComparableScalarEncoding.EncodeComparand(encoded), nestedScalarType);
        return ComparableScalarEncoding.EncodeComparand(encoded);
    }

    private sealed record SetLowering(int Ordinal, int Members, bool PerMember, bool IsCollection, string MemberTypes);
}
