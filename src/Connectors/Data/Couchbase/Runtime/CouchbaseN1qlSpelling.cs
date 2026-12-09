using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Core;
using Koan.Data.Core.Model;

namespace Koan.Data.Connector.Couchbase.Runtime;

internal sealed class CouchbaseN1qlSpelling : IFilterSpelling<string>
{
    public static readonly FilterSupport N1qlSupport = FilterSupport.Of(
        [
            FilterOperator.Eq, FilterOperator.Ne, FilterOperator.Gt, FilterOperator.Gte,
            FilterOperator.Lt, FilterOperator.Lte, FilterOperator.In, FilterOperator.Nin,
            FilterOperator.StartsWith, FilterOperator.EndsWith, FilterOperator.Contains,
            FilterOperator.Exists
        ],
        [
            FilterOperator.Has, FilterOperator.HasAny, FilterOperator.HasAll,
            FilterOperator.HasNone, FilterOperator.Size, FilterOperator.HasContains, FilterOperator.Exists
        ],
        nestedPaths: true,
        ignoreCase: false) with
    {
        SupportsNegation = true
    };

    private const string OrderElement = "koan_order_element";

    private readonly Type _entityType;
    private readonly MappingPlan? _mapping;
    private readonly string _identityMemberName;
    private readonly Dictionary<string, object?> _parameters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _parameterByValue = new(StringComparer.Ordinal);
    private int _ordinal;

    public CouchbaseN1qlSpelling(Type entityType, MappingPlan? mapping = null)
    {
        _entityType = entityType ?? throw new ArgumentNullException(nameof(entityType));
        _mapping = mapping;
        _identityMemberName = EntityDescriptor.For(entityType).Identity.Name;
    }

    public FilterSupport Support => N1qlSupport;
    public IReadOnlyDictionary<string, object?> Parameters => _parameters;

    public string And(IReadOnlyList<string> operands)
    {
        var distinct = operands.Distinct(StringComparer.Ordinal).ToArray();
        return distinct.Length switch
        {
            0 => "TRUE",
            1 => distinct[0],
            _ => "(" + string.Join(" AND ", distinct) + ")"
        };
    }

    public string Or(IReadOnlyList<string> operands)
    {
        var distinct = operands.Distinct(StringComparer.Ordinal).ToArray();
        return distinct.Length switch
        {
            0 => "FALSE",
            1 => distinct[0],
            _ => "(" + string.Join(" OR ", distinct) + ")"
        };
    }

    public string Not(string operand) => $"NOT IFMISSINGORNULL({operand}, FALSE)";

    public string Eq(FilterField field, object? value, bool ignoreCase)
    {
        var path = ResolveFieldPath(field, MappingConsumer.Filter, out var resolved);
        if (value is null) return $"{path} IS NOT VALUED";
        return $"{path} = {Add(EncodeComparand(field, resolved, value, MappingConsumer.Filter))}";
    }

    public string Ne(FilterField field, object? value, bool ignoreCase)
    {
        var path = ResolveFieldPath(field, MappingConsumer.Filter, out var resolved);
        if (value is null) return $"{path} IS VALUED";
        return $"({path} IS NOT VALUED OR {path} != {Add(EncodeComparand(field, resolved, value, MappingConsumer.Filter))})";
    }

    public string Gt(FilterField field, object? value) => Compare(field, ">", value);
    public string Gte(FilterField field, object? value) => Compare(field, ">=", value);
    public string Lt(FilterField field, object? value) => Compare(field, "<", value);
    public string Lte(FilterField field, object? value) => Compare(field, "<=", value);

    public string StartsWith(FilterField field, string value, bool ignoreCase)
    {
        var path = ResolveFieldPath(field, MappingConsumer.Filter, out _);
        return $"{path} LIKE {Add(EscapeLike(value) + "%")}";
    }

    public string EndsWith(FilterField field, string value, bool ignoreCase)
    {
        var path = ResolveFieldPath(field, MappingConsumer.Filter, out _);
        return $"{path} LIKE {Add("%" + EscapeLike(value))}";
    }

    public string Contains(FilterField field, string value, bool ignoreCase)
    {
        var path = ResolveFieldPath(field, MappingConsumer.Filter, out _);
        return $"{path} LIKE {Add("%" + EscapeLike(value) + "%")}";
    }

    public string Exists(FilterField field, bool exists)
    {
        var path = ResolveFieldPath(field, MappingConsumer.Filter, out _);
        return exists ? $"{path} IS VALUED" : $"{path} IS NOT VALUED";
    }

    public string In(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
        => Membership(field, values, negate: false);

    public string Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
        => Membership(field, values, negate: true);

    public string Has(FilterField field, object? value, bool ignoreCase)
    {
        var path = ResolveFieldPath(field, MappingConsumer.Filter, out var resolved);
        if (value is null)
            return $"ANY elementValue IN {path} SATISFIES elementValue IS NULL END";
        return $"{Add(EncodeCollectionComparand(field, resolved, value))} IN {path}";
    }

    public string HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        if (values.Count == 0) return "FALSE";
        var path = ResolveFieldPath(field, MappingConsumer.Filter, out var resolved);
        var encoded = EncodeSet(field, resolved, values, isCollection: true, out var hasNull);
        if (encoded.Length == 0)
            return $"ANY elementValue IN {path} SATISFIES elementValue IS NULL END";
        var anyVal = $"ANY elementValue IN {path} SATISFIES elementValue IN {Add(encoded)} END";
        return hasNull
            ? $"({anyVal} OR ANY elementValue IN {path} SATISFIES elementValue IS NULL END)"
            : anyVal;
    }

    public string HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        if (values.Count == 0) return "TRUE";
        var path = ResolveFieldPath(field, MappingConsumer.Filter, out var resolved);
        var encoded = EncodeSet(field, resolved, values, isCollection: true, out var hasNull);
        var parts = new List<string>(2);
        if (encoded.Length > 0)
            parts.Add($"EVERY elementValue IN {Add(encoded)} SATISFIES elementValue IN {path} END");
        if (hasNull)
            parts.Add($"ANY elementValue IN {path} SATISFIES elementValue IS NULL END");
        return parts.Count == 1 ? parts[0] : "(" + string.Join(" AND ", parts) + ")";
    }

    public string HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        if (values.Count == 0) return "TRUE";
        var path = ResolveFieldPath(field, MappingConsumer.Filter, out var resolved);
        var encoded = EncodeSet(field, resolved, values, isCollection: true, out var hasNull);
        var parts = new List<string>(2);
        if (encoded.Length > 0)
            parts.Add($"EVERY elementValue IN IFMISSINGORNULL({path}, []) SATISFIES elementValue NOT IN {Add(encoded)} END");
        if (hasNull)
            parts.Add($"EVERY elementValue IN IFMISSINGORNULL({path}, []) SATISFIES elementValue IS NOT NULL END");
        return parts.Count == 1 ? parts[0] : "(" + string.Join(" AND ", parts) + ")";
    }

    public string Size(FilterField field, int size)
    {
        if (size < 0) return "FALSE";
        var path = ResolveFieldPath(field, MappingConsumer.Filter, out _);
        return size == 0
            ? $"ARRAY_LENGTH(IFMISSINGORNULL({path}, [])) = 0"
            : $"ARRAY_LENGTH({path}) = {Add(size)}";
    }

    public string HasContains(FilterField field, string value, bool ignoreCase)
    {
        var path = ResolveFieldPath(field, MappingConsumer.Filter, out _);
        return $"ANY elementValue IN IFMISSINGORNULL({path}, []) SATISFIES elementValue LIKE {Add("%" + EscapeLike(value) + "%")} END";
    }

    /// <summary>The ORDER BY of every term of <paramref name="sorts"/> and the identity, or the identity alone with
    /// <c>Ordered</c> false when one term cannot be spelled (the window is applied whole or not at all).</summary>
    internal (string OrderSql, bool Ordered) BuildOrder(IReadOnlyList<SortSpec> sorts)
    {
        if (sorts.Count == 0)
            return ("META(doc).id ASC", true);

        var parts = new List<string>(sorts.Count + 1);
        foreach (var sort in sorts)
        {
            if (!TypeClassification.IsSimple(sort.Path.ValueType))
                return ("META(doc).id ASC", false);

            string expr;
            if (sort.Path.TraversesCollection || sort.Aggregation != SortAggregation.None)
            {
                var aggregate = CollectionOrderValue(sort.Path, sort.Aggregation);
                if (aggregate is null)
                    return ("META(doc).id ASC", false);
                expr = aggregate;
            }
            else if (!TryResolveOrderField(sort, out expr))
            {
                return ("META(doc).id ASC", false);
            }

            parts.Add(expr + (sort.Desc ? " DESC" : " ASC"));
        }

        parts.Add("META(doc).id ASC");
        return (string.Join(", ", parts), true);
    }

    internal string ResolveIndexTerm(FieldPath path)
    {
        var resolved = FieldPathResolver.Resolve(_entityType, path);
        var expr = ResolveFieldPathCore(path, resolved, MappingConsumer.Index);
        return expr.StartsWith("doc.", StringComparison.Ordinal) ? expr[4..] : expr;
    }

    private string Compare(FilterField field, string op, object? value)
    {
        if (value is null) return "FALSE";
        var path = ResolveFieldPath(field, MappingConsumer.Filter, out var resolved);
        if (UsesEnumNames(field.Path, resolved, MappingConsumer.Filter) && value is Enum enumeration)
        {
            var enumExpr = EnumOrderValue(path, resolved.ComparableType);
            var numeric = Convert.ToDecimal(enumeration, CultureInfo.InvariantCulture);
            return $"{enumExpr} {op} {Add(numeric)}";
        }
        return $"{path} {op} {Add(EncodeComparand(field, resolved, value, MappingConsumer.Filter))}";
    }

    private string Membership(FilterField field, IReadOnlyList<object> values, bool negate)
    {
        var path = ResolveFieldPath(field, MappingConsumer.Filter, out var resolved);
        var encoded = EncodeSet(field, resolved, values, isCollection: false, out var hasNull);

        if (encoded.Length == 0)
        {
            return values.Count == 0
                ? (negate ? "TRUE" : "FALSE")
                : (negate ? $"{path} IS VALUED" : $"{path} IS NOT VALUED");
        }

        if (!negate)
        {
            return hasNull
                ? $"({path} IS NOT VALUED OR {path} IN {Add(encoded)})"
                : $"{path} IN {Add(encoded)}";
        }

        return hasNull
            ? $"({path} IS VALUED AND {path} NOT IN {Add(encoded)})"
            : $"({path} IS NOT VALUED OR {path} NOT IN {Add(encoded)})";
    }

    private string ResolveFieldPath(FilterField field, MappingConsumer consumer, out ResolvedField resolved)
    {
        resolved = FieldPathResolver.Resolve(_entityType, field.Path);
        return ResolveFieldPathCore(field.Path, resolved, consumer);
    }

    private string ResolveFieldPathCore(FieldPath path, ResolvedField resolved, MappingConsumer consumer)
    {
        if (resolved.IsManaged)
            return "doc." + CouchbasePath.Quote([resolved.StorageName!]);

        var logical = resolved.CanonicalPath ?? path;
        if (_mapping is not null)
        {
            var use = _mapping.Use(MappingPath.Of(logical.Segments.ToArray()), consumer);
            var binding = use.Bindings.Count == 1
                ? use.Bindings[0]
                : throw new NotSupportedException(
                    $"Couchbase cannot use multi-binding logical path '{path}' as one SQL++ value.");
            return "doc." + CouchbasePath.Quote([binding.PhysicalPath.Name, .. binding.PhysicalPath.Segments]);
        }

        var segments = logical.Segments;
        var expr = "doc";
        for (var i = 0; i < segments.Count; i++)
        {
            var isDynamic = resolved.DynamicSegments is not null &&
                            i < resolved.DynamicSegments.Count &&
                            resolved.DynamicSegments[i];
            if (isDynamic)
            {
                // Address dictionary keys via parameterized N1QL dynamic property syntax .[$pN]
                // so backslashes, quotes, dollar signs, dots, and Unicode keys are preserved verbatim.
                expr += $".[{Add(segments[i])}]";
            }
            else if (i < resolved.Members.Count)
            {
                expr += "." + CouchbasePath.Quote(MemberJsonName(resolved.Members[i], segments[i]));
            }
            else
            {
                expr += "." + CouchbasePath.Quote(JsonNamingPolicy.CamelCase.ConvertName(segments[i]));
            }
        }

        return expr;
    }

    private bool TryResolveOrderField(SortSpec sort, out string value)
    {
        try
        {
            var path = FieldPath.Of(sort.Path.Members.Select(static member => member.Name).ToArray());
            var resolved = FieldPathResolver.Resolve(_entityType, path);
            if (resolved.DynamicSegments is not null)
            {
                value = string.Empty;
                return false;
            }
            value = ResolveFieldPathCore(path, resolved, MappingConsumer.Order);
            if (UsesEnumNames(path, resolved, MappingConsumer.Order))
                value = EnumOrderValue(value, resolved.ComparableType);
            return true;
        }
        catch (Exception ex) when (ex is InvalidFilterFieldException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            value = string.Empty;
            return false;
        }
    }

    private string? CollectionOrderValue(MemberPath path, SortAggregation aggregation)
    {
        var function = aggregation switch
        {
            SortAggregation.Max or SortAggregation.None => "ARRAY_MAX",
            SortAggregation.Min => "ARRAY_MIN",
            _ => null
        };
        if (function is null || _mapping is not null) return null;

        var boundary = path.CollectionSegmentIndex;
        if (boundary <= 0 || boundary >= path.Members.Count) return null;
        for (var i = boundary; i < path.Members.Count; i++)
        {
            if (IsCollection(MemberValueType(path.Members[i])))
                return null;
        }

        var collection = CouchbasePath.Quote(path.Members.Take(boundary).Select(static m => MemberJsonName(m, m.Name)));
        var leaf = CouchbasePath.Quote(path.Members.Skip(boundary).Select(static m => MemberJsonName(m, m.Name)));
        var value = $"{OrderElement}.{leaf}";
        if ((Nullable.GetUnderlyingType(path.ValueType) ?? path.ValueType).IsEnum)
            value = EnumOrderValue(value, path.ValueType);
        return $"{function}(ARRAY {value} FOR {OrderElement} IN doc.{collection} END)";
    }

    private object? EncodeComparand(FilterField field, ResolvedField resolved, object? value, MappingConsumer consumer)
    {
        var converted = FilterValueConverter.Convert(value, resolved.ComparableType);
        if (_mapping is not null && !resolved.TargetsCollection)
        {
            var logical = resolved.CanonicalPath ?? field.Path;
            var binding = _mapping.Use(MappingPath.Of(logical.Segments.ToArray()), consumer).Bindings.Single();
            converted = binding.Encode(converted);
        }
        return ComparableScalarEncoding.EncodeComparand(converted);
    }

    private object? EncodeCollectionComparand(FilterField field, ResolvedField resolved, object? value)
    {
        var converted = FilterValueConverter.Convert(value, resolved.ComparableType);
        return ComparableScalarEncoding.EncodeComparand(converted);
    }

    private object?[] EncodeSet(
        FilterField field,
        ResolvedField resolved,
        IReadOnlyList<object?> values,
        bool isCollection,
        out bool hasNull)
    {
        var encoded = new List<object?>(values.Count);
        hasNull = false;
        foreach (var value in values)
        {
            if (value is null)
            {
                hasNull = true;
                continue;
            }
            encoded.Add(isCollection
                ? EncodeCollectionComparand(field, resolved, value)
                : EncodeComparand(field, resolved, value, MappingConsumer.Filter));
        }
        return encoded.ToArray();
    }

    private bool UsesEnumNames(FieldPath path, ResolvedField resolved, MappingConsumer consumer)
        => (Nullable.GetUnderlyingType(resolved.ComparableType) ?? resolved.ComparableType).IsEnum
            && (_mapping is null || _mapping.Use(MappingPath.Of((resolved.CanonicalPath ?? path).Segments.ToArray()), consumer)
                .Bindings.Single().Descriptor.Codec is null);

    private static string EnumOrderValue(string value, Type enumType)
        => $"(CASE {value} {string.Join(" ", EnumStorageEncoding.OrderedValues(enumType).Select(pair =>
            $"WHEN {JsonSerializer.Serialize(pair.Key, CouchbaseDocumentSerialization.Options)} THEN {pair.Value.ToString(CultureInfo.InvariantCulture)}"))} ELSE NULL END)";

    private static string MemberJsonName(MemberInfo member, string fallback)
    {
        if (member.GetCustomAttribute<JsonPropertyNameAttribute>() is { } attr &&
            !string.IsNullOrEmpty(attr.Name))
        {
            return attr.Name;
        }
        return JsonNamingPolicy.CamelCase.ConvertName(member.Name ?? fallback);
    }

    private static Type MemberValueType(MemberInfo member) => member switch
    {
        PropertyInfo property => property.PropertyType,
        FieldInfo field => field.FieldType,
        _ => typeof(object)
    };

    private static bool IsCollection(Type type)
        => type != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type);

    private static string EscapeLike(object? value)
        => (Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty)
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private string Add(object? value)
    {
        var cacheKey = $"{value?.GetType().FullName ?? "null"}:{JsonSerializer.Serialize(value, CouchbaseDocumentSerialization.Options)}";
        if (_parameterByValue.TryGetValue(cacheKey, out var existing))
            return "$" + existing;

        var name = "p" + _ordinal++;
        _parameters.Add(name, value);
        _parameterByValue.Add(cacheKey, name);
        return "$" + name;
    }
}
