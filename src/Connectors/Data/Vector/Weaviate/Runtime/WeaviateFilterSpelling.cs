using System.Collections;
using System.Globalization;
using System.Text;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Vector.Connector.Weaviate;

internal sealed class WeaviateFilterSpelling : IFilterSpelling<string>
{
    private const string NeverTerm = "__koan_never__";

    internal static readonly WeaviateFilterSpelling Instance = new();

    private WeaviateFilterSpelling()
    {
    }

    public FilterSupport Support { get; } = FilterSupport.Uniform(
        nestedPaths: true,
        ignoreCase: false,
        FilterOperator.Eq,
        FilterOperator.Ne,
        FilterOperator.In,
        FilterOperator.Nin,
        FilterOperator.Has,
        FilterOperator.HasAny,
        FilterOperator.HasAll,
        FilterOperator.HasNone,
        FilterOperator.Size,
        FilterOperator.Exists) with
    {
        SupportsNegation = false
    };

    public string And(IReadOnlyList<string> operands) =>
        Group("And", operands);

    public string Or(IReadOnlyList<string> operands) =>
        Group("Or", operands);

    public string Not(string operand) =>
        throw new NotSupportedException("Weaviate cannot push negation.");

    public string Eq(FilterField field, object? value, bool ignoreCase)
    {
        EnsureValidField(field, ignoreCase);
        return value is null
            ? Contains("ContainsNone", [Presence(field.Path.Segments)])
            : Contains("ContainsAny", [Value(field.Path.Segments, value)]);
    }

    public string Ne(FilterField field, object? value, bool ignoreCase)
    {
        EnsureValidField(field, ignoreCase);
        return value is null
            ? Contains("ContainsAny", [Presence(field.Path.Segments)])
            : Contains("ContainsNone", [Value(field.Path.Segments, value)]);
    }

    public string In(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
    {
        EnsureValidField(field, ignoreCase);
        var (hasNull, nonNull) = PartitionValues(field.Path.Segments, values, Value);
        if (nonNull.Count == 0)
        {
            return hasNull
                ? Contains("ContainsNone", [Presence(field.Path.Segments)])
                : Contains("ContainsAny", [NeverTerm]);
        }

        var valueFilter = Contains("ContainsAny", nonNull);
        return hasNull
            ? Group("Or", [Contains("ContainsNone", [Presence(field.Path.Segments)]), valueFilter])
            : valueFilter;
    }

    public string Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
    {
        EnsureValidField(field, ignoreCase);
        var (hasNull, nonNull) = PartitionValues(field.Path.Segments, values, Value);
        if (nonNull.Count == 0)
        {
            return hasNull
                ? Contains("ContainsAny", [Presence(field.Path.Segments)])
                : Contains("ContainsNone", [NeverTerm]);
        }

        var valueFilter = Contains("ContainsNone", nonNull);
        return hasNull
            ? Group("And", [Contains("ContainsAny", [Presence(field.Path.Segments)]), valueFilter])
            : valueFilter;
    }

    public string Has(FilterField field, object? value, bool ignoreCase)
    {
        EnsureValidField(field, ignoreCase);
        return Contains("ContainsAny", [Element(field.Path.Segments, value)]);
    }

    public string HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        EnsureValidField(field, ignoreCase);
        if (values.Count == 0) return Contains("ContainsAny", [NeverTerm]);
        return Contains("ContainsAny", values.Select(value => Element(field.Path.Segments, value)));
    }

    public string HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        EnsureValidField(field, ignoreCase);
        if (values.Count == 0) return Contains("ContainsNone", [NeverTerm]);
        return Contains("ContainsAll", values.Select(value => Element(field.Path.Segments, value)));
    }

    public string HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        EnsureValidField(field, ignoreCase);
        if (values.Count == 0) return Contains("ContainsNone", [NeverTerm]);
        return Contains("ContainsNone", values.Select(value => Element(field.Path.Segments, value)));
    }

    public string Size(FilterField field, int size)
    {
        ValidatePath(field.Path.Segments);
        if (size < 0) return Contains("ContainsAny", [NeverTerm]);
        return Contains("ContainsAny", [SizeTerm(field.Path.Segments, size)]);
    }

    public string Exists(FilterField field, bool exists)
    {
        ValidatePath(field.Path.Segments);
        return Contains(exists ? "ContainsAny" : "ContainsNone", [Presence(field.Path.Segments)]);
    }

    internal static IReadOnlyList<string> Project(DataObject? metadata, string scopeIdentity)
    {
        if (metadata is null && string.IsNullOrEmpty(scopeIdentity)) return [];

        var terms = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(scopeIdentity))
            terms.Add(ScopeTerm(scopeIdentity));

        if (metadata is not null)
        {
            foreach (var property in metadata.Properties)
                ProjectValue(terms, [property.Name], property.Value);
        }

        return terms.Order(StringComparer.Ordinal).ToArray();
    }

    internal static string? ScopeCondition(string scopeIdentity) =>
        string.IsNullOrEmpty(scopeIdentity)
            ? null
            : Contains("ContainsAny", [ScopeTerm(scopeIdentity)]);

    internal static string? CombineWithScope(string? filter, string scopeIdentity)
    {
        var scope = ScopeCondition(scopeIdentity);
        if (scope is null && filter is null) return null;
        if (scope is null) return filter;
        if (filter is null) return scope;
        return Group("And", [scope, filter]);
    }

    private static void ProjectValue(HashSet<string> terms, IReadOnlyList<string> path, object? value)
    {
        if (value is not null) terms.Add(Presence(path));
        terms.Add(Value(path, value));
        switch (value)
        {
            case DataObject data:
                foreach (var property in data.Properties)
                    ProjectValue(terms, [.. path, property.Name], property.Value);
                break;
            case DataArray array:
                terms.Add(SizeTerm(path, array.Items.Count));
                foreach (var item in array.Items) terms.Add(Element(path, item));
                break;
        }
    }

    private static (bool HasNull, List<string> Terms) PartitionValues(
        IReadOnlyList<string> path,
        IReadOnlyList<object> values,
        Func<IReadOnlyList<string>, object?, string> encode)
    {
        var hasNull = false;
        var terms = new List<string>(values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            if (values[i] is null) hasNull = true;
            else terms.Add(encode(path, values[i]));
        }
        return (hasNull, terms);
    }

    private static string Group(string operation, IEnumerable<string> operands)
    {
        var values = operands.ToArray();
        if (values.Length == 0)
            throw new NotSupportedException("Weaviate cannot translate an empty boolean filter group.");
        if (values.Length == 1) return values[0];
        return $"{{operator:{operation},operands:[{string.Join(',', values)}]}}";
    }

    private static string Contains(string operation, IEnumerable<string> terms)
    {
        var values = terms.Distinct(StringComparer.Ordinal).ToArray();
        if (values.Length == 0)
            throw new NotSupportedException("Weaviate cannot translate an empty filter value set.");
        return $"{{path:[\"{Infrastructure.Constants.Wire.Terms}\"],operator:{operation},valueText:[{string.Join(',', values.Select(static value => $"\"{value}\""))}]}}";
    }

    private static string ScopeTerm(string scopeIdentity) =>
        "s." + Base64Url(Encoding.UTF8.GetBytes(scopeIdentity));

    private static string Presence(IReadOnlyList<string> path) => "p." + PathToken(path);
    private static string Value(IReadOnlyList<string> path, object? value) => "v." + PathToken(path) + "." + Token(value);
    private static string Element(IReadOnlyList<string> path, object? value) => "e." + PathToken(path) + "." + Token(value);
    private static string SizeTerm(IReadOnlyList<string> path, int value) =>
        "z." + PathToken(path) + "." + value.ToString(CultureInfo.InvariantCulture);

    private static string PathToken(IReadOnlyList<string> path) => Base64Url(Encoding.UTF8.GetBytes(
        string.Join('\u001f', path.Select(segment => segment.Length.ToString(CultureInfo.InvariantCulture) + ":" + segment))));

    private static string Token(object? value) => Base64Url(Encoding.UTF8.GetBytes(Canonical(value)));

    private static string Canonical(object? value) => value switch
    {
        null => "n",
        string text => "s:" + text,
        bool boolean => boolean ? "b:1" : "b:0",
        sbyte or byte or short or ushort or int or uint or long or ulong or decimal =>
            "d:" + Convert.ToDecimal(value, CultureInfo.InvariantCulture).ToString("G29", CultureInfo.InvariantCulture),
        float single when float.IsFinite(single) => FormatFloat(single),
        double dbl when double.IsFinite(dbl) => FormatFloat(dbl),
        Guid guid => "g:" + guid.ToString("D"),
        DateOnly date => "da:" + date.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly time => "ti:" + time.ToString("O", CultureInfo.InvariantCulture),
        DateTime date => "dt:" + date.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset date => "do:" + date.ToString("O", CultureInfo.InvariantCulture),
        TimeSpan duration => "du:" + duration.ToString("c", CultureInfo.InvariantCulture),
        byte[] bytes => "by:" + Convert.ToBase64String(bytes),
        DataArray array => "a:[" + string.Join(',', array.Items.Select(Canonical)) + "]",
        DataObject data => "o:{" + string.Join(',', data.Properties.Select(property =>
            property.Name.Length.ToString(CultureInfo.InvariantCulture) + ":" + property.Name + "=" + Canonical(property.Value))) + "}",
        IDictionary dictionary => "o:{" + string.Join(',', dictionary.Cast<DictionaryEntry>()
            .Select(entry => entry.Key?.ToString() is { } name
                ? name.Length.ToString(CultureInfo.InvariantCulture) + ":" + name + "=" + Canonical(entry.Value)
                : throw new NotSupportedException("Weaviate filter object keys must be strings."))) + "}",
        IEnumerable sequence => "a:[" + string.Join(',', sequence.Cast<object?>().Select(Canonical)) + "]",
        _ => throw new NotSupportedException($"Weaviate cannot encode filter value type '{value.GetType().FullName}'.")
    };

    private static string FormatFloat(double value)
    {
        try
        {
            return "d:" + Convert.ToDecimal(value, CultureInfo.InvariantCulture).ToString("G29", CultureInfo.InvariantCulture);
        }
        catch (OverflowException)
        {
            return "f:" + value.ToString("R", CultureInfo.InvariantCulture);
        }
    }

    private static void EnsureValidField(FilterField field, bool ignoreCase)
    {
        if (ignoreCase)
            throw new NotSupportedException($"Weaviate does not support case-insensitive comparison on '{field.Path}'.");
        ValidatePath(field.Path.Segments);
    }

    private static void ValidatePath(IReadOnlyList<string> path)
    {
        if (path.Count == 0 || path.Any(string.IsNullOrWhiteSpace))
            throw new NotSupportedException("Weaviate filter path cannot be empty.");
    }

    private static string Base64Url(ReadOnlySpan<byte> value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
