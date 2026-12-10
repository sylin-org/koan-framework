using System.Text.Json;

namespace Koan.Data.Abstractions.Filtering;

/// <summary>Options controlling DSL parsing (currently case-insensitivity for string comparisons).</summary>
public sealed class FilterParseOptions
{
    public bool IgnoreCase { get; init; }
}

/// <summary>
/// Parses the Koan JSON filter DSL into the normalized <see cref="Filter"/> AST. The DSL
/// surface (Mongo-flavoured: <c>$and/$or/$not/$nor</c>, <c>$eq/$ne/$gt/$gte/$lt/$lte</c>,
/// <c>$in/$nin/$all/$size/$exists/$between</c>, <c>$like</c> on collection leaves, wildcard strings,
/// <c>$options.ignoreCase</c>)
/// is preserved; the keyword maps to a scalar or collection operator based on the resolved
/// leaf type — e.g. <c>{ "Tags": { "$in": ["x"] } }</c> on a <c>List&lt;string&gt;</c> field
/// becomes <see cref="FilterOperator.HasAny"/> (overlap), which is the fix for the original
/// <c>$in</c>-on-collection crash. Redundant operators are lowered here (<c>$nor</c> →
/// <c>Not(AnyOf)</c>, <c>$between</c> → <c>AllOf(Gte, Lte)</c>, wildcards → StartsWith/EndsWith/Contains).
///
/// Fails loud: malformed JSON, an unknown operator, a non-array <c>$in</c>, or <c>$size</c>
/// on a scalar field, or a range operator (<c>$gt/$gte/$lt/$lte/$between</c>) on a collection field, throws <see cref="FilterParseException"/>; an unknown field throws
/// <see cref="InvalidFilterFieldException"/>. Both map to <c>400</c> in the web layer.
/// </summary>
public static class JsonFilterParser
{
    /// <summary>Match-everything filter (empty conjunction is vacuously true).</summary>
    public static Filter MatchAll { get; } = new AllOf(Array.Empty<Filter>());

    public static Filter Parse<T>(string? json, FilterParseOptions? options = null)
        => Parse(typeof(T), json, options);

    public static Filter Parse(Type entityType, string? json, FilterParseOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(json)) return MatchAll;

        JsonDocument doc;
        try { doc = JsonDocument.Parse(Normalize(json!)); }
        catch (Exception ex) { throw new FilterParseException($"Invalid filter JSON: {ex.Message}", ex); }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new FilterParseException("Filter JSON must be an object.");
            return ParseObject(entityType, doc.RootElement, (options ?? new FilterParseOptions()).IgnoreCase);
        }
    }

    private static string Normalize(string input)
    {
        var s = input.Trim();
        // Tolerate single-quoted JSON from querystrings, but only when there are no real double
        // quotes to corrupt. (The old builder also blanket-Uri-unescaped the payload, which
        // mangled values containing % or quotes — that is intentionally dropped here.)
        if (!s.Contains('"') && s.Contains('\'')) s = s.Replace('\'', '"');
        return s;
    }

    private static Filter ParseObject(Type entityType, JsonElement obj, bool ignoreCase)
    {
        ignoreCase = MergeOptions(obj, ignoreCase);

        if (obj.TryGetProperty("$and", out var andTok) && andTok.ValueKind == JsonValueKind.Array)
            return new AllOf(andTok.EnumerateArray().Select(c => ParseObject(entityType, AsObject(c, "$and"), ignoreCase)).ToList());
        if (obj.TryGetProperty("$or", out var orTok) && orTok.ValueKind == JsonValueKind.Array)
            return new AnyOf(orTok.EnumerateArray().Select(c => ParseObject(entityType, AsObject(c, "$or"), ignoreCase)).ToList());
        if (obj.TryGetProperty("$nor", out var norTok) && norTok.ValueKind == JsonValueKind.Array)
            return new Not(new AnyOf(norTok.EnumerateArray().Select(c => ParseObject(entityType, AsObject(c, "$nor"), ignoreCase)).ToList()));
        if (obj.TryGetProperty("$not", out var notTok) && notTok.ValueKind == JsonValueKind.Object)
            return new Not(ParseObject(entityType, notTok, ignoreCase));

        var clauses = new List<Filter>();
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.StartsWith('$')) continue; // operators incl. $options handled above/inline
            var path = FieldPath.Of(prop.Name.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            var field = FieldPathResolver.Resolve(entityType, path); // throws InvalidFilterFieldException -> 400
            clauses.Add(ParseComparison(path, field, prop.Value, ignoreCase));
        }

        return clauses.Count switch
        {
            0 => MatchAll,
            1 => clauses[0],
            _ => new AllOf(clauses)
        };
    }

    private static Filter ParseComparison(FieldPath path, ResolvedField field, JsonElement token, bool ignoreCase)
    {
        var ic = ignoreCase && field.ComparableType == typeof(string);

        if (token.ValueKind != JsonValueKind.Object)
        {
            if (field.TargetsCollection)
                return Leaf(path, FilterOperator.Has, Scalar(token, field.ComparableType), ic);

            if (field.ComparableType == typeof(string) && token.ValueKind == JsonValueKind.String)
            {
                var (pattern, op) = ClassifyWildcard(token.GetString() ?? string.Empty);
                return Leaf(path, op, FilterValue.Of(pattern), ic);
            }

            return Leaf(path, FilterOperator.Eq, Scalar(token, field.ComparableType), ic);
        }

        var clauses = new List<Filter>();
        foreach (var prop in token.EnumerateObject())
        {
            if (prop.Name == "$options") continue;
            clauses.Add(ParseOperator(path, field, prop.Name, prop.Value, ic));
        }
        return clauses.Count switch
        {
            0 => MatchAll,
            1 => clauses[0],
            _ => new AllOf(clauses)
        };
    }

    private static Filter ParseOperator(FieldPath path, ResolvedField field, string op, JsonElement value, bool ic)
    {
        var coll = field.TargetsCollection;
        switch (op)
        {
            case "$eq": return coll ? Leaf(path, FilterOperator.Has, Scalar(value, field.ComparableType), ic) : Leaf(path, FilterOperator.Eq, Scalar(value, field.ComparableType), ic);
            case "$ne": return coll ? new Not(Leaf(path, FilterOperator.Has, Scalar(value, field.ComparableType), ic)) : Leaf(path, FilterOperator.Ne, Scalar(value, field.ComparableType), ic);
            case "$gt": RequireOrdered(coll, op, path); return Leaf(path, FilterOperator.Gt, Scalar(value, field.ComparableType), ic);
            case "$gte": RequireOrdered(coll, op, path); return Leaf(path, FilterOperator.Gte, Scalar(value, field.ComparableType), ic);
            case "$lt": RequireOrdered(coll, op, path); return Leaf(path, FilterOperator.Lt, Scalar(value, field.ComparableType), ic);
            case "$lte": RequireOrdered(coll, op, path); return Leaf(path, FilterOperator.Lte, Scalar(value, field.ComparableType), ic);
            case "$in": return Leaf(path, coll ? FilterOperator.HasAny : FilterOperator.In, SetVal(value, op, field.ComparableType), ic);
            case "$nin": return Leaf(path, coll ? FilterOperator.HasNone : FilterOperator.Nin, SetVal(value, op, field.ComparableType), ic);
            case "$all":
                if (!coll) throw new FilterParseException($"'$all' requires a collection field ('{path}').");
                return Leaf(path, FilterOperator.HasAll, SetVal(value, op, field.ComparableType), ic);
            case "$size":
                if (!coll) throw new FilterParseException($"'$size' requires a collection field ('{path}').");
                return Leaf(path, FilterOperator.Size, Scalar(value, typeof(long)), ic);
            case "$exists":
                return Leaf(path, FilterOperator.Exists, FilterValue.Of(value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : true), ic);
            case "$between":
                RequireOrdered(coll, op, path);
                if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 2)
                    throw new FilterParseException($"'$between' requires a 2-element array ('{path}').");
                return new AllOf(new Filter[]
                {
                    Leaf(path, FilterOperator.Gte, Scalar(value[0], field.ComparableType), ic),
                    Leaf(path, FilterOperator.Lte, Scalar(value[1], field.ComparableType), ic)
                });
            case "$contains":
                return coll ? Leaf(path, FilterOperator.Has, Scalar(value, field.ComparableType), ic) : Leaf(path, FilterOperator.Contains, Scalar(value, field.ComparableType), ic);
            case "$like":
                // Collection-element substring, collection leaves only. On a scalar leaf the corrective
                // names $contains, which already owns scalar substring — $like never silently widens.
                if (!coll)
                    throw new FilterParseException(
                        $"'$like' requires a collection field ('{path}'); for substring inside a scalar string use '$contains'.");
                return Leaf(path, FilterOperator.HasContains, Scalar(value, field.ComparableType), ic);
            default:
                throw new FilterParseException($"Unknown filter operator '{op}' on field '{path}'.");
        }
    }

    /// <summary>A range comparison orders one value; a collection field has no order, so the corrective names the element operators.</summary>
    private static void RequireOrdered(bool collection, string op, FieldPath path)
    {
        if (collection)
            throw new FilterParseException(
                $"'{op}' is not valid on the collection field '{path}'; use '$eq', '$in', '$all' or '$size' to match its elements.");
    }

    private static bool MergeOptions(JsonElement obj, bool parent)
    {
        if (obj.TryGetProperty("$options", out var opts) && opts.ValueKind == JsonValueKind.Object
            && opts.TryGetProperty("ignoreCase", out var ic) && ic.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return ic.GetBoolean();
        return parent;
    }

    private static (string Pattern, FilterOperator Op) ClassifyWildcard(string s)
    {
        var starts = s.StartsWith('*');
        var ends = s.EndsWith('*');
        if (starts && ends) return (s.Trim('*'), FilterOperator.Contains);
        if (starts) return (s.TrimStart('*'), FilterOperator.EndsWith);
        if (ends) return (s.TrimEnd('*'), FilterOperator.StartsWith);
        return (s, FilterOperator.Eq);
    }

    private static FieldFilter Leaf(FieldPath path, FilterOperator op, FilterValue value, bool ic) => new(path, op, value, ic);

    private static FilterValue Scalar(JsonElement t, Type? targetType = null) => FilterValue.Of(Operand(t, targetType));

    private static FilterValue SetVal(JsonElement t, string op, Type? targetType = null)
        => t.ValueKind == JsonValueKind.Array
            ? FilterValue.Many(t.EnumerateArray().Select(item => Operand(item, targetType)).ToList())
            : throw new FilterParseException($"'{op}' requires an array.");

    /// <summary>An operand read for a field; a value an enum field cannot take is refused here, never later at evaluation.</summary>
    private static object? Operand(JsonElement e, Type? targetType)
    {
        var raw = JsonToClr(e, targetType);
        // An array or object is never one value of a typed scalar field (a string field compares its text).
        if (e.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
        {
            var scalar = targetType is null ? typeof(long) : Nullable.GetUnderlyingType(targetType) ?? targetType;
            if (scalar != typeof(string) && scalar != typeof(object))
                throw new FilterParseException($"A {e.ValueKind.ToString().ToLowerInvariant()} is not a value of {scalar.Name}.");
        }
        if (raw is not null && targetType is not null && IsCoercedAtEvaluation(Nullable.GetUnderlyingType(targetType) ?? targetType))
        {
            try { FilterValueConverter.Convert(raw, targetType); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new FilterParseException($"'{(raw is string s && s.Length <= 64 ? s : "the value")}' is not a value of {(Nullable.GetUnderlyingType(targetType) ?? targetType).Name}.", ex);
            }
        }
        return raw;
    }

    /// <summary>The leaf types whose operand the evaluator coerces with <see cref="FilterValueConverter"/>: a value that cannot be coerced is refused at parse.</summary>
    private static bool IsCoercedAtEvaluation(Type type)
        => type.IsEnum || type.IsPrimitive && type != typeof(char) || type == typeof(decimal) || type == typeof(Guid)
           || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan);

    private static JsonElement AsObject(JsonElement t, string op)
        => t.ValueKind == JsonValueKind.Object ? t : throw new FilterParseException($"'{op}' operands must be objects.");

    private static object? JsonToClr(JsonElement e, Type? targetType = null) => e.ValueKind switch
    {
        JsonValueKind.Number => targetType == typeof(decimal) && e.TryGetDecimal(out var dec)
            ? (object)dec
            : e.TryGetInt64(out var l) ? (object)l : e.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => e.GetString(),
        _ => e.GetRawText()
    };
}
