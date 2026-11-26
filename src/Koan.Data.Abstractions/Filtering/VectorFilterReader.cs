using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Koan.Data.Abstractions.Filtering;

/// <summary>
/// Parses the Koan JSON filter DSL into the unified <see cref="Filter"/> AST for <b>schemaless
/// vector metadata</b> (AI-0036 §9 / DATA-0097 P1). The schemaless twin of
/// <see cref="JsonFilterParser"/>: it accepts the same Mongo-flavoured surface
/// (<c>$and/$or/$not/$nor</c>, <c>$eq/$ne/$gt/$gte/$lt/$lte</c>, <c>$in/$nin/$exists/$between/$contains</c>,
/// wildcard strings, <c>$options.ignoreCase</c>) so a filter authored for <c>?filter=</c> reads the
/// same here, and lowers redundant forms identically (<c>$nor</c> → <c>Not(AnyOf)</c>, <c>$between</c>
/// → <c>AllOf(Gte,Lte)</c>, leading/trailing wildcards → StartsWith/EndsWith/Contains).
/// </summary>
/// <remarks>
/// Two forced differences from <see cref="JsonFilterParser"/>, both because vector metadata has no
/// CLR type to resolve against:
/// <list type="bullet">
/// <item>No <c>FieldPathResolver</c> / <c>FilterValueConverter</c>: a field is a metadata key
/// (<see cref="FieldPath.Of(string[])"/> on the dotted name) and scalars keep their JSON-normalized
/// CLR type (long/double/bool/string/DateTime/DateTimeOffset/Guid) — the coercion contract (AI-0036 §9.2.6).</item>
/// <item>Collection-ness cannot be inferred, so the scalar keywords keep scalar meaning (<c>$in</c> →
/// <see cref="FilterOperator.In"/>, not HasAny) and array-valued metadata uses the <b>explicit</b>
/// collection keywords <c>$has/$hasAny/$hasAll/$hasNone/$size</c>. (The CLR-typed
/// <see cref="JsonFilterParser"/> infers these from the field type; the schemaless reader requires
/// intent.)</item>
/// </list>
/// Fail-loud, never silently widen: null input is "no filter" (returns null → full kNN); a supplied
/// but malformed/unknown-operator/interior-wildcard filter throws <see cref="FilterParseException"/>.
/// An already-built <see cref="Filter"/> passes through unchanged (the facade escape hatch).
/// </remarks>
public static class VectorFilterReader
{
    /// <summary>
    /// Reads a metadata filter. Returns null only for genuinely-absent input (null); throws
    /// <see cref="FilterParseException"/> when a filter is supplied but invalid.
    /// </summary>
    public static Filter? Read(object? input, FilterParseOptions? options = null)
    {
        var ignoreCase = (options ?? new FilterParseOptions()).IgnoreCase;

        switch (input)
        {
            case null:
                return null;                       // no filter -> full kNN
            case Filter f:
                return f;                          // already built (facade passthrough; legacy ParseOrThrow parity)
            case string s:
                if (string.IsNullOrWhiteSpace(s)) return null;
                return ParseJsonString(s, ignoreCase);
            case JsonDocument doc:
                return ParseRootElement(doc.RootElement, ignoreCase);
            case JsonElement elem:
                return ParseRootElement(elem, ignoreCase);
            case JsonNode node:
                return ParseJsonString(node.ToJsonString(), ignoreCase);
        }

        // Inspect dictionaries and anonymous/CLR objects directly so DateTime, DateTimeOffset, Guid, etc.
        // keep their exact CLR types instead of turning into strings through a JSON round-trip.
        if (TryGetClrEntries(input, out var entries))
            return ParseClrObject(entries, ignoreCase);

        // Fallback to JSON for any remaining custom convertible shapes
        try
        {
            var json = JsonSerializer.Serialize(input);
            return ParseJsonString(json, ignoreCase);
        }
        catch (FilterParseException) { throw; }
        catch (Exception ex)
        {
            throw new FilterParseException($"Invalid vector filter JSON: {ex.Message}", ex);
        }
    }

    private static Filter? ParseJsonString(string json, bool ignoreCase)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(Normalize(json)); }
        catch (Exception ex) { throw new FilterParseException($"Invalid vector filter JSON: {ex.Message}", ex); }

        using (doc)
        {
            return ParseRootElement(doc.RootElement, ignoreCase);
        }
    }

    private static Filter? ParseRootElement(JsonElement elem, bool ignoreCase)
    {
        if (elem.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (elem.ValueKind != JsonValueKind.Object)
            throw new FilterParseException("Vector filter must be a JSON object (or null).");
        return ParseObject(elem, ignoreCase);
    }

    private static string Normalize(string input)
    {
        var s = input.Trim();
        if (!s.Contains('"') && s.Contains('\'')) s = s.Replace('\'', '"');
        return s;
    }

    // ==================== JsonElement path ====================

    private static Filter ParseObject(JsonElement obj, bool ignoreCase)
    {
        ignoreCase = MergeOptions(obj, ignoreCase);

        if (obj.TryGetProperty("$and", out var andTok) && andTok.ValueKind == JsonValueKind.Array)
            return new AllOf(andTok.EnumerateArray().Select(c => ParseObject(AsObject(c, "$and"), ignoreCase)).ToList());
        if (obj.TryGetProperty("$or", out var orTok) && orTok.ValueKind == JsonValueKind.Array)
            return new AnyOf(orTok.EnumerateArray().Select(c => ParseObject(AsObject(c, "$or"), ignoreCase)).ToList());
        if (obj.TryGetProperty("$nor", out var norTok) && norTok.ValueKind == JsonValueKind.Array)
            return new Not(new AnyOf(norTok.EnumerateArray().Select(c => ParseObject(AsObject(c, "$nor"), ignoreCase)).ToList()));
        if (obj.TryGetProperty("$not", out var notTok) && notTok.ValueKind == JsonValueKind.Object)
            return new Not(ParseObject(notTok, ignoreCase));

        var clauses = new List<Filter>();
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.StartsWith('$')) continue; // $options handled inline
            var path = FieldPath.Of(prop.Name.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            clauses.Add(ParseComparison(path, prop.Value, ignoreCase));
        }

        return clauses.Count switch
        {
            0 => JsonFilterParser.MatchAll,
            1 => clauses[0],
            _ => new AllOf(clauses)
        };
    }

    private static Filter ParseComparison(FieldPath path, JsonElement token, bool ignoreCase)
    {
        if (token.ValueKind != JsonValueKind.Object)
        {
            if (token.ValueKind == JsonValueKind.String)
            {
                var (pattern, op) = ClassifyWildcard(token.GetString() ?? string.Empty, path);
                return Leaf(path, op, FilterValue.Of(pattern), ignoreCase);
            }
            return Leaf(path, FilterOperator.Eq, Scalar(token), ignoreCase);
        }

        var clauses = new List<Filter>();
        foreach (var prop in token.EnumerateObject())
        {
            if (prop.Name == "$options") continue;
            clauses.Add(ParseOperator(path, prop.Name, prop.Value, ignoreCase));
        }
        return clauses.Count switch
        {
            0 => JsonFilterParser.MatchAll,
            1 => clauses[0],
            _ => new AllOf(clauses)
        };
    }

    private static Filter ParseOperator(FieldPath path, string op, JsonElement value, bool ic)
    {
        switch (op.ToLowerInvariant())
        {
            case "$eq": return Leaf(path, FilterOperator.Eq, Scalar(value), ic);
            case "$ne": return Leaf(path, FilterOperator.Ne, Scalar(value), ic);
            case "$gt": return Leaf(path, FilterOperator.Gt, Scalar(value), ic);
            case "$gte": return Leaf(path, FilterOperator.Gte, Scalar(value), ic);
            case "$lt": return Leaf(path, FilterOperator.Lt, Scalar(value), ic);
            case "$lte": return Leaf(path, FilterOperator.Lte, Scalar(value), ic);
            case "$in": return Leaf(path, FilterOperator.In, SetVal(value, op), ic);
            case "$nin": return Leaf(path, FilterOperator.Nin, SetVal(value, op), ic);
            case "$exists":
                return Leaf(path, FilterOperator.Exists, FilterValue.Of(value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : true), ic);
            case "$between":
                if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 2)
                    throw new FilterParseException($"'$between' requires a 2-element array ('{path}').");
                return new AllOf(new Filter[] { Leaf(path, FilterOperator.Gte, Scalar(value[0]), ic), Leaf(path, FilterOperator.Lte, Scalar(value[1]), ic) });
            case "$contains": return Leaf(path, FilterOperator.Contains, Scalar(value), ic);
            // explicit collection operators (schemaless: type cannot be inferred)
            case "$has": return Leaf(path, FilterOperator.Has, Scalar(value), ic);
            case "$hasany": return Leaf(path, FilterOperator.HasAny, SetVal(value, op), ic);
            case "$all":
            case "$hasall": return Leaf(path, FilterOperator.HasAll, SetVal(value, op), ic);
            case "$hasnone": return Leaf(path, FilterOperator.HasNone, SetVal(value, op), ic);
            case "$size": return Leaf(path, FilterOperator.Size, Scalar(value), ic);
            default:
                throw new FilterParseException($"Unknown vector filter operator '{op}' on field '{path}'.");
        }
    }

    private static bool MergeOptions(JsonElement obj, bool parent)
    {
        if (obj.TryGetProperty("$options", out var opts) && opts.ValueKind == JsonValueKind.Object
            && opts.TryGetProperty("ignoreCase", out var ic) && ic.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return ic.GetBoolean();
        return parent;
    }

    // ==================== Direct CLR object / dictionary path ====================

    private static Filter ParseClrObject(IReadOnlyList<KeyValuePair<string, object?>> entries, bool ignoreCase)
    {
        ignoreCase = MergeClrOptions(entries, ignoreCase);

        if (TryGetEntry(entries, "$and", out var andVal) && andVal is IEnumerable andSeq and not string)
            return new AllOf(andSeq.Cast<object?>().Select(c => ParseClrObject(AsClrEntries(c, "$and"), ignoreCase)).ToList());
        if (TryGetEntry(entries, "$or", out var orVal) && orVal is IEnumerable orSeq and not string)
            return new AnyOf(orSeq.Cast<object?>().Select(c => ParseClrObject(AsClrEntries(c, "$or"), ignoreCase)).ToList());
        if (TryGetEntry(entries, "$nor", out var norVal) && norVal is IEnumerable norSeq and not string)
            return new Not(new AnyOf(norSeq.Cast<object?>().Select(c => ParseClrObject(AsClrEntries(c, "$nor"), ignoreCase)).ToList()));
        if (TryGetEntry(entries, "$not", out var notVal) && TryGetClrEntries(notVal, out var notEntries))
            return new Not(ParseClrObject(notEntries, ignoreCase));

        var clauses = new List<Filter>();
        foreach (var kv in entries)
        {
            if (kv.Key.StartsWith('$')) continue;
            var path = FieldPath.Of(kv.Key.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            clauses.Add(ParseClrComparison(path, kv.Value, ignoreCase));
        }

        return clauses.Count switch
        {
            0 => JsonFilterParser.MatchAll,
            1 => clauses[0],
            _ => new AllOf(clauses)
        };
    }

    private static Filter ParseClrComparison(FieldPath path, object? value, bool ignoreCase)
    {
        if (value is JsonElement je)
            return ParseComparison(path, je, ignoreCase);

        if (TryGetClrEntries(value, out var opEntries))
        {
            var clauses = new List<Filter>();
            foreach (var kv in opEntries)
            {
                if (kv.Key == "$options") continue;
                clauses.Add(ParseClrOperator(path, kv.Key, kv.Value, ignoreCase));
            }
            return clauses.Count switch
            {
                0 => JsonFilterParser.MatchAll,
                1 => clauses[0],
                _ => new AllOf(clauses)
            };
        }

        if (value is string str)
        {
            var (pattern, op) = ClassifyWildcard(str, path);
            return Leaf(path, op, FilterValue.Of(pattern), ignoreCase);
        }

        return Leaf(path, FilterOperator.Eq, FilterValue.Of(NormalizeClrScalar(value)), ignoreCase);
    }

    private static Filter ParseClrOperator(FieldPath path, string op, object? value, bool ic)
    {
        if (value is JsonElement je)
            return ParseOperator(path, op, je, ic);

        switch (op.ToLowerInvariant())
        {
            case "$eq": return Leaf(path, FilterOperator.Eq, ScalarClr(value), ic);
            case "$ne": return Leaf(path, FilterOperator.Ne, ScalarClr(value), ic);
            case "$gt": return Leaf(path, FilterOperator.Gt, ScalarClr(value), ic);
            case "$gte": return Leaf(path, FilterOperator.Gte, ScalarClr(value), ic);
            case "$lt": return Leaf(path, FilterOperator.Lt, ScalarClr(value), ic);
            case "$lte": return Leaf(path, FilterOperator.Lte, ScalarClr(value), ic);
            case "$in": return Leaf(path, FilterOperator.In, SetValClr(value, op), ic);
            case "$nin": return Leaf(path, FilterOperator.Nin, SetValClr(value, op), ic);
            case "$exists":
                return Leaf(path, FilterOperator.Exists, FilterValue.Of(value is bool b ? b : true), ic);
            case "$between":
                if (value is not IEnumerable seq || value is string or byte[])
                    throw new FilterParseException($"'$between' requires a 2-element array ('{path}').");
                var items = seq.Cast<object?>().ToArray();
                if (items.Length != 2)
                    throw new FilterParseException($"'$between' requires a 2-element array ('{path}').");
                return new AllOf(new Filter[]
                {
                    Leaf(path, FilterOperator.Gte, ScalarClr(items[0]), ic),
                    Leaf(path, FilterOperator.Lte, ScalarClr(items[1]), ic)
                });
            case "$contains": return Leaf(path, FilterOperator.Contains, ScalarClr(value), ic);
            case "$has": return Leaf(path, FilterOperator.Has, ScalarClr(value), ic);
            case "$hasany": return Leaf(path, FilterOperator.HasAny, SetValClr(value, op), ic);
            case "$all":
            case "$hasall": return Leaf(path, FilterOperator.HasAll, SetValClr(value, op), ic);
            case "$hasnone": return Leaf(path, FilterOperator.HasNone, SetValClr(value, op), ic);
            case "$size": return Leaf(path, FilterOperator.Size, ScalarClr(value), ic);
            default:
                throw new FilterParseException($"Unknown vector filter operator '{op}' on field '{path}'.");
        }
    }

    private static bool MergeClrOptions(IReadOnlyList<KeyValuePair<string, object?>> entries, bool parent)
    {
        if (TryGetEntry(entries, "$options", out var opts) && TryGetClrEntries(opts, out var optEntries)
            && TryGetEntry(optEntries, "ignoreCase", out var ic) && ic is bool b)
            return b;
        return parent;
    }

    private static bool TryGetEntry(IReadOnlyList<KeyValuePair<string, object?>> entries, string key, out object? value)
    {
        for (var i = 0; i < entries.Count; i++)
        {
            if (string.Equals(entries[i].Key, key, StringComparison.Ordinal))
            {
                value = entries[i].Value;
                return true;
            }
        }
        value = null;
        return false;
    }

    private static IReadOnlyList<KeyValuePair<string, object?>> AsClrEntries(object? candidate, string op)
        => TryGetClrEntries(candidate, out var entries)
            ? entries
            : throw new FilterParseException($"'{op}' operands must be objects.");

    private static bool TryGetClrEntries(object? candidate, out IReadOnlyList<KeyValuePair<string, object?>> entries)
    {
        entries = [];
        if (candidate is null) return false;

        if (candidate is IEnumerable<KeyValuePair<string, object?>> typedDict)
        {
            entries = typedDict.ToArray();
            return true;
        }

        if (candidate is IDictionary dict)
        {
            var list = new List<KeyValuePair<string, object?>>(dict.Count);
            foreach (DictionaryEntry entry in dict)
            {
                var key = entry.Key?.ToString()
                    ?? throw new FilterParseException("Vector filter dictionary keys cannot be null.");
                list.Add(new KeyValuePair<string, object?>(key, entry.Value));
            }
            entries = list;
            return true;
        }

        var type = candidate.GetType();
        if (type.IsPrimitive || type.IsEnum || candidate is string or decimal or Guid or DateTime or DateTimeOffset
            or DateOnly or TimeOnly or TimeSpan or byte[] or IEnumerable or JsonNode or JsonElement or JsonDocument)
        {
            return false;
        }

        var props = type.GetProperties(BindingFlags.Instance | BindingFlags.Public);
        var propList = new List<KeyValuePair<string, object?>>(props.Length);
        foreach (var prop in props)
        {
            if (!prop.CanRead || prop.GetIndexParameters().Length != 0) continue;
            propList.Add(new KeyValuePair<string, object?>(prop.Name, prop.GetValue(candidate)));
        }
        entries = propList;
        return true;
    }

    private static FilterValue ScalarClr(object? value) => FilterValue.Of(NormalizeClrScalar(value));

    private static FilterValue SetValClr(object? value, string op)
    {
        if (value is JsonElement je) return SetVal(je, op);
        if (value is IEnumerable seq and not string and not byte[])
            return FilterValue.Many(seq.Cast<object?>().Select(NormalizeClrScalar).ToList());
        throw new FilterParseException($"'{op}' requires an array.");
    }

    private static object? NormalizeClrScalar(object? value) => value switch
    {
        null => null,
        sbyte or byte or short or ushort or int or uint or long => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        float or double => Convert.ToDouble(value, CultureInfo.InvariantCulture),
        decimal d => Convert.ToDouble(d, CultureInfo.InvariantCulture),
        DateTime or DateTimeOffset or Guid or DateOnly or TimeOnly or TimeSpan or bool or string => value,
        Enum e => EnumStorageEncoding.Format(e),
        JsonElement je => JsonToClr(je),
        _ => value
    };

    // ==================== Shared helpers ====================

    private static (string Pattern, FilterOperator Op) ClassifyWildcard(string s, FieldPath path)
    {
        var starts = s.StartsWith('*');
        var ends = s.EndsWith('*');
        var core = s.Trim('*');
        // AI-0036 §9.2.4: no lossy coercion. An interior wildcard has no exact unified target.
        if (core.Contains('*'))
            throw new FilterParseException(
                $"Vector filter pattern '{s}' on '{path}' has an interior wildcard, which has no exact " +
                $"representation; only leading/trailing '*' (StartsWith/EndsWith/Contains) are supported.");
        if (starts && ends) return (core, FilterOperator.Contains);
        if (starts) return (core, FilterOperator.EndsWith);
        if (ends) return (core, FilterOperator.StartsWith);
        return (s, FilterOperator.Eq);
    }

    private static FieldFilter Leaf(FieldPath path, FilterOperator op, FilterValue value, bool ic) => new(path, op, value, ic);

    private static FilterValue Scalar(JsonElement t) => FilterValue.Of(JsonToClr(t));

    private static FilterValue SetVal(JsonElement t, string op)
        => t.ValueKind == JsonValueKind.Array
            ? FilterValue.Many(t.EnumerateArray().Select(JsonToClr).ToList())
            : throw new FilterParseException($"'{op}' requires an array.");

    private static JsonElement AsObject(JsonElement t, string op)
        => t.ValueKind == JsonValueKind.Object ? t : throw new FilterParseException($"'{op}' operands must be objects.");

    private static object? JsonToClr(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Number => e.TryGetInt64(out var l) ? (object)l : e.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => e.GetString(),
        _ => e.GetRawText()
    };
}
