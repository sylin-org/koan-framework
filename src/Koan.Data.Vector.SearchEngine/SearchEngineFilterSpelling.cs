using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Vector.SearchEngine;

/// <summary>Constant-cardinality nested metadata projection and <see cref="IFilterSpelling{TNode}"/> for Lucene search-engine vector stores.</summary>
public sealed class SearchEngineFilterSpelling : IFilterSpelling<JsonObject>
{
    private const string ValuesField = $"{SearchEngineConstants.Wire.Index}.{SearchEngineConstants.Wire.Values}";
    private const string ExistsField = $"{SearchEngineConstants.Wire.Index}.{SearchEngineConstants.Wire.Exists}";
    private const string SizesField = $"{SearchEngineConstants.Wire.Index}.{SearchEngineConstants.Wire.Sizes}";

    public static readonly SearchEngineFilterSpelling Instance = new();

    private SearchEngineFilterSpelling()
    {
    }

    public FilterSupport Support { get; } = FilterSupport.Uniform(
        nestedPaths: true,
        ignoreCase: false,
        FilterOperator.Eq, FilterOperator.Ne,
        FilterOperator.Gt, FilterOperator.Gte, FilterOperator.Lt, FilterOperator.Lte,
        FilterOperator.In, FilterOperator.Nin,
        FilterOperator.Has, FilterOperator.HasAny, FilterOperator.HasAll, FilterOperator.HasNone,
        FilterOperator.HasContains,
        FilterOperator.Size, FilterOperator.Exists);

    public JsonObject And(IReadOnlyList<JsonObject> operands) =>
        new()
        {
            ["bool"] = new JsonObject
            {
                ["filter"] = ToArray(operands)
            }
        };

    public JsonObject Or(IReadOnlyList<JsonObject> operands) =>
        new()
        {
            ["bool"] = new JsonObject
            {
                ["should"] = ToArray(operands),
                ["minimum_should_match"] = 1
            }
        };

    public JsonObject Not(JsonObject operand) =>
        new()
        {
            ["bool"] = new JsonObject
            {
                ["must_not"] = new JsonArray(operand.DeepClone())
            }
        };

    public JsonObject Eq(FilterField field, object? value, bool ignoreCase)
    {
        EnsureCaseSensitive(ignoreCase, FilterOperator.Eq, field);
        var path = PathKey(field.Path);
        return value is null
            ? Not(Term(ExistsField, path))
            : NestedTerm(ValuesField, path, Canonical(value));
    }

    public JsonObject Ne(FilterField field, object? value, bool ignoreCase)
        => Not(Eq(field, value, ignoreCase));

    public JsonObject Gt(FilterField field, object? value)
        => NestedRange(ValuesField, PathKey(field.Path), "gt", value);

    public JsonObject Gte(FilterField field, object? value)
        => NestedRange(ValuesField, PathKey(field.Path), "gte", value);

    public JsonObject Lt(FilterField field, object? value)
        => NestedRange(ValuesField, PathKey(field.Path), "lt", value);

    public JsonObject Lte(FilterField field, object? value)
        => NestedRange(ValuesField, PathKey(field.Path), "lte", value);

    public JsonObject In(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
    {
        EnsureCaseSensitive(ignoreCase, FilterOperator.In, field);
        if (values.Count == 0)
            return NeverMatch();

        var tokens = new List<string>(values.Count);
        foreach (var value in values)
            tokens.Add(Canonical(value));

        return NestedTerms(ValuesField, PathKey(field.Path), tokens);
    }

    public JsonObject Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
        => Not(In(field, values, ignoreCase));

    public JsonObject Has(FilterField field, object? value, bool ignoreCase)
    {
        EnsureCaseSensitive(ignoreCase, FilterOperator.Has, field);
        var path = PathKey(field.Path);
        return value is null
            ? Not(Term(ExistsField, path))
            : NestedTerm(ValuesField, path, Canonical(value));
    }

    public JsonObject HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        EnsureCaseSensitive(ignoreCase, FilterOperator.HasAny, field);
        var path = PathKey(field.Path);
        var tokens = new List<string>(values.Count);
        var hasNull = false;
        foreach (var value in values)
        {
            if (value is null) hasNull = true;
            else tokens.Add(Canonical(value));
        }

        if (!hasNull)
            return tokens.Count == 0 ? NeverMatch() : NestedTerms(ValuesField, path, tokens);

        var branches = new List<JsonObject>(2);
        if (tokens.Count > 0)
            branches.Add(NestedTerms(ValuesField, path, tokens));
        branches.Add(Not(Term(ExistsField, path)));
        return branches.Count == 1 ? branches[0] : Or(branches);
    }

    public JsonObject HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        EnsureCaseSensitive(ignoreCase, FilterOperator.HasAll, field);
        if (values.Count == 0)
            return new JsonObject { ["match_all"] = new JsonObject() };

        var clauses = new JsonObject[values.Count];
        for (var i = 0; i < values.Count; i++)
            clauses[i] = Has(field, values[i], ignoreCase);
        return And(clauses);
    }

    public JsonObject HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
        => Not(HasAny(field, values, ignoreCase));

    public JsonObject HasContains(FilterField field, string value, bool ignoreCase)
    {
        EnsureCaseSensitive(ignoreCase, FilterOperator.HasContains, field);
        ArgumentNullException.ThrowIfNull(value);
        var path = PathKey(field.Path);
        var escaped = value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("*", "\\*", StringComparison.Ordinal)
            .Replace("?", "\\?", StringComparison.Ordinal);
        var pattern = $"s:*{escaped}*";

        return Nested(ValuesField, path, new JsonObject
        {
            ["wildcard"] = new JsonObject
            {
                [$"{ValuesField}.{SearchEngineConstants.Wire.Value}"] = new JsonObject
                {
                    ["value"] = pattern
                }
            }
        });
    }

    public JsonObject Size(FilterField field, int size)
    {
        var path = PathKey(field.Path);
        if (size < 0)
            throw new NotSupportedException($"SearchEngine cannot push negative Size '{size}' on '{field.Path}'.");

        return NestedTerm(SizesField, path, SizeToken(size));
    }

    public JsonObject Exists(FilterField field, bool exists)
    {
        var term = Term(ExistsField, PathKey(field.Path));
        return exists ? term : Not(term);
    }

    public static JsonObject? CombineWithScope(JsonObject? filter, string? scopeIdentity)
    {
        var hasScope = !string.IsNullOrEmpty(scopeIdentity);
        if (filter is null && !hasScope)
            return null;

        var clauses = new JsonArray();
        if (hasScope)
            clauses.Add(Term(SearchEngineConstants.Wire.Scope, scopeIdentity!));
        if (filter is not null)
            clauses.Add(filter.DeepClone());

        return new JsonObject
        {
            ["bool"] = new JsonObject
            {
                ["filter"] = clauses
            }
        };
    }

    public static void WriteProjection(Utf8JsonWriter writer, DataObject metadata)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(metadata);

        var projection = new Projection();
        foreach (var property in metadata.Properties)
            Add(projection, [property.Name], property.Value);

        writer.WriteStartObject();
        WriteEntries(writer, SearchEngineConstants.Wire.Values, projection.Values);
        writer.WritePropertyName(SearchEngineConstants.Wire.Exists);
        writer.WriteStartArray();
        foreach (var path in projection.Exists.Order(StringComparer.Ordinal))
            writer.WriteStringValue(path);
        writer.WriteEndArray();
        WriteEntries(writer, SearchEngineConstants.Wire.Sizes, projection.Sizes);
        writer.WriteEndObject();
    }

    private static void Add(Projection projection, IReadOnlyList<string> path, object? value)
    {
        var key = PathKey(path);
        projection.Exists.Add(key);
        switch (value)
        {
            case null:
                return;
            case DataObject data:
                foreach (var property in data.Properties)
                    Add(projection, [.. path, property.Name], property.Value);
                return;
            case DataArray array:
                AddValue(projection.Sizes, key, SizeToken(array.Items.Count));
                foreach (var item in array.Items)
                {
                    if (item is DataObject nested)
                    {
                        foreach (var property in nested.Properties)
                            Add(projection, [.. path, property.Name], property.Value);
                    }
                    else if (item is DataArray)
                    {
                        throw new NotSupportedException(
                            $"SearchEngine cannot project nested array at path '{string.Join('.', path)}'.");
                    }
                    else if (item is not null)
                    {
                        AddValue(projection.Values, key, Canonical(item));
                    }
                }
                return;
            default:
                AddValue(projection.Values, key, Canonical(value));
                return;
        }
    }

    private static void WriteEntries(
        Utf8JsonWriter writer,
        string name,
        IReadOnlyDictionary<string, List<string>> values)
    {
        writer.WritePropertyName(name);
        writer.WriteStartArray();
        foreach (var entry in values.OrderBy(static item => item.Key, StringComparer.Ordinal))
        {
            foreach (var value in entry.Value)
            {
                writer.WriteStartObject();
                writer.WriteString(SearchEngineConstants.Wire.Path, entry.Key);
                writer.WriteString(SearchEngineConstants.Wire.Value, value);
                writer.WriteEndObject();
            }
        }
        writer.WriteEndArray();
    }

    private static void AddValue(Dictionary<string, List<string>> map, string key, string value)
    {
        if (!map.TryGetValue(key, out var values)) map[key] = values = [];
        values.Add(value);
    }

    private static JsonObject Term(string field, string value) =>
        new()
        {
            ["term"] = new JsonObject
            {
                [field] = value
            }
        };

    private static JsonObject NestedTerm(string field, string path, string value) =>
        Nested(field, path, Term($"{field}.{SearchEngineConstants.Wire.Value}", value));

    private static JsonObject NestedTerms(string field, string path, IReadOnlyList<string> values)
    {
        var array = new JsonArray();
        for (var i = 0; i < values.Count; i++)
            array.Add(values[i]);

        return Nested(field, path, new JsonObject
        {
            ["terms"] = new JsonObject
            {
                [$"{field}.{SearchEngineConstants.Wire.Value}"] = array
            }
        });
    }

    private static JsonObject NestedRange(string field, string path, string operation, object? value)
    {
        if (value is null)
            throw new NotSupportedException($"SearchEngine cannot push null range value on '{path}'.");

        return Nested(field, path, new JsonObject
        {
            ["range"] = new JsonObject
            {
                [$"{field}.{SearchEngineConstants.Wire.Value}"] = new JsonObject
                {
                    [operation] = Canonical(value)
                }
            }
        });
    }

    private static JsonObject Nested(string field, string path, JsonObject condition) =>
        new()
        {
            ["nested"] = new JsonObject
            {
                ["path"] = field,
                ["query"] = new JsonObject
                {
                    ["bool"] = new JsonObject
                    {
                        ["filter"] = new JsonArray(
                            Term($"{field}.{SearchEngineConstants.Wire.Path}", path),
                            condition)
                    }
                }
            }
        };

    private static JsonObject NeverMatch() =>
        new()
        {
            ["bool"] = new JsonObject
            {
                ["must_not"] = new JsonArray(new JsonObject { ["match_all"] = new JsonObject() })
            }
        };

    private static JsonArray ToArray(IReadOnlyList<JsonObject> operands)
    {
        var array = new JsonArray();
        for (var i = 0; i < operands.Count; i++)
            array.Add(operands[i].DeepClone());
        return array;
    }

    private static void EnsureCaseSensitive(bool ignoreCase, FilterOperator op, FilterField field)
    {
        if (ignoreCase)
            throw new NotSupportedException(
                $"SearchEngine does not support case-insensitive '{op}' on '{field.Path}'.");
    }

    private static string Canonical(object value) => value switch
    {
        string text => "s:" + text,
        bool boolean => boolean ? "b:1" : "b:0",
        sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal =>
            "n:" + Sortable(Convert.ToDouble(value, CultureInfo.InvariantCulture)),
        Guid guid => "g:" + guid.ToString("D"),
        DateOnly date => "d:" + date.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly time => "t:" + time.ToString("O", CultureInfo.InvariantCulture),
        DateTime date => "dt:" + date.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset date => "dto:" + date.ToString("O", CultureInfo.InvariantCulture),
        TimeSpan duration => "du:" + duration.ToString("c", CultureInfo.InvariantCulture),
        byte[] bytes => "x:" + Convert.ToBase64String(bytes),
        Enum enumeration => "n:" + Sortable(Convert.ToDouble(enumeration, CultureInfo.InvariantCulture)),
        _ => throw new NotSupportedException(
            $"SearchEngine cannot serialize filter value type '{value.GetType().FullName}'.")
    };

    private static string Sortable(double value)
    {
        if (!double.IsFinite(value))
            throw new NotSupportedException("SearchEngine cannot serialize non-finite numeric filter values.");

        var bits = unchecked((ulong)BitConverter.DoubleToInt64Bits(value));
        bits = (bits & 0x8000_0000_0000_0000UL) != 0 ? ~bits : bits ^ 0x8000_0000_0000_0000UL;
        return bits.ToString("x16", CultureInfo.InvariantCulture);
    }

    private static string SizeToken(int value) => value.ToString("x8", CultureInfo.InvariantCulture);

    private static string PathKey(FieldPath path) => PathKey(path.Segments);

    private static string PathKey(IReadOnlyList<string> segments)
    {
        if (segments.Count == 0 || segments.Any(static segment => string.IsNullOrWhiteSpace(segment)))
            throw new NotSupportedException(
                $"SearchEngine cannot address empty field path '{string.Join('.', segments)}'.");

        return Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(string.Join('\u001f', segments)))).ToLowerInvariant();
    }

    private sealed class Projection
    {
        internal Dictionary<string, List<string>> Values { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> Exists { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, List<string>> Sizes { get; } = new(StringComparer.Ordinal);
    }
}
