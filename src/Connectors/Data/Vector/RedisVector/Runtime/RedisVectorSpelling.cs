using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Vector.Connector.RedisVector;

/// <summary>
/// Redis Search query text: metadata terms are projected into fixed TAG fields on write and spelled back into
/// TAG and prefix queries here. Numeric ranges stay residual because the fixed schema holds no per-path NUMERIC
/// fields; the shared vector layer widens candidates and evaluates them in memory.
/// </summary>
internal sealed class RedisVectorSpelling : IFilterSpelling<string>
{
    internal static readonly RedisVectorSpelling Instance = new();

    private RedisVectorSpelling()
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
        FilterOperator.Exists);

    public string And(IReadOnlyList<string> operands) => Group(" ", operands);

    public string Or(IReadOnlyList<string> operands) => Group(" | ", operands);

    public string Not(string operand) => $"-({operand})";

    public string Eq(FilterField field, object? value, bool ignoreCase)
    {
        Valid(field, ignoreCase);
        var path = PathHash(field.Path.Segments);
        return value is null
            ? Not(Match(Infrastructure.Constants.Wire.Present, path))
            : Match(Infrastructure.Constants.Wire.Scalar, ValueToken(path, Canonical(value)));
    }

    public string Ne(FilterField field, object? value, bool ignoreCase) => Not(Eq(field, value, ignoreCase));

    public string In(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
    {
        Valid(field, ignoreCase);
        return Any(field, values, Infrastructure.Constants.Wire.Scalar);
    }

    public string Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => Not(In(field, values, ignoreCase));

    public string Has(FilterField field, object? value, bool ignoreCase)
    {
        Valid(field, ignoreCase);
        return Match(Infrastructure.Constants.Wire.Elements, Element(field, value));
    }

    public string HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        Valid(field, ignoreCase);
        return Any(field, values, Infrastructure.Constants.Wire.Elements);
    }

    public string HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        Valid(field, ignoreCase);
        if (values.Count == 0) return "*";
        return Group(" ", values.Select(value => Match(Infrastructure.Constants.Wire.Elements, Element(field, value))).ToArray());
    }

    public string HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => Not(HasAny(field, values, ignoreCase));

    public string Size(FilterField field, int size)
    {
        Valid(field, ignoreCase: false);
        if (size < 0) return Never;
        var prefix = PathHash(field.Path.Segments) + "s";
        return size == 0
            ? Not($"@{Infrastructure.Constants.Wire.Sizes}:{{{prefix}*}}")
            : Match(Infrastructure.Constants.Wire.Sizes, prefix + size.ToString(CultureInfo.InvariantCulture));
    }

    public string Exists(FilterField field, bool exists)
    {
        Valid(field, ignoreCase: false);
        var present = Match(Infrastructure.Constants.Wire.Present, PathHash(field.Path.Segments));
        return exists ? present : Not(present);
    }

    /// <summary>Projects one neutral metadata object into the fixed TAG field values Redis indexes.</summary>
    internal static RedisVectorProjection Project(DataObject? metadata)
    {
        if (metadata is null) return RedisVectorProjection.Empty;
        var present = new HashSet<string>(StringComparer.Ordinal);
        var scalar = new HashSet<string>(StringComparer.Ordinal);
        var elements = new HashSet<string>(StringComparer.Ordinal);
        var sizes = new HashSet<string>(StringComparer.Ordinal);
        Visit(metadata, [], present, scalar, elements, sizes);
        return new RedisVectorProjection(Join(present), Join(scalar), Join(elements), Join(sizes));
    }

    private static void Visit(
        DataObject data,
        IReadOnlyList<string> prefix,
        ISet<string> present,
        ISet<string> scalar,
        ISet<string> elements,
        ISet<string> sizes)
    {
        foreach (var property in data.Properties)
        {
            var path = prefix.Concat([property.Name]).ToArray();
            var pathHash = PathHash(path);
            if (property.Value is not null) present.Add(pathHash);
            switch (property.Value)
            {
                case null:
                    break;
                case DataObject nested:
                    Visit(nested, path, present, scalar, elements, sizes);
                    break;
                case DataArray array:
                    if (array.Items.Count > 0)
                        sizes.Add(pathHash + "s" + array.Items.Count.ToString(CultureInfo.InvariantCulture));
                    foreach (var item in array.Items)
                        if (TryCanonical(item, out var canonical))
                            elements.Add(ValueToken(pathHash, canonical));
                    break;
                default:
                    if (TryCanonical(property.Value, out var value)) scalar.Add(ValueToken(pathHash, value));
                    break;
            }
        }
    }

    private string Any(FilterField field, IReadOnlyList<object?> values, string wire)
    {
        if (values.Count == 0) return Never;
        var matches = values
            .Select(value => Match(wire, wire == Infrastructure.Constants.Wire.Scalar
                ? ValueToken(PathHash(field.Path.Segments), Canonical(value!))
                : Element(field, value)))
            .ToArray();
        return matches.Length == 1 ? matches[0] : $"({string.Join(" | ", matches)})";
    }

    private static string Element(FilterField field, object? value) =>
        ValueToken(PathHash(field.Path.Segments), Canonical(value!));

    private static string Group(string separator, IReadOnlyList<string> operands)
    {
        if (operands.Count == 0) return "*";
        return operands.Count == 1
            ? operands[0]
            : $"({string.Join(separator, operands)})";
    }

    private static string Match(string field, string token) => $"@{field}:{{{token}}}";

    private static string Join(IEnumerable<string> values) => string.Join(
        Infrastructure.Constants.Wire.TagSeparatorCharacter,
        values.OrderBy(static value => value, StringComparer.Ordinal));

    private static string ValueToken(string pathHash, string canonical) =>
        Hex(pathHash + "\n" + canonical);

    internal static string PathHash(IReadOnlyList<string> segments)
    {
        if (segments.Count == 0 || segments.Any(static segment => string.IsNullOrWhiteSpace(segment)))
            throw new NotSupportedException("RedisVector filter path cannot be empty.");
        var value = new StringBuilder();
        foreach (var segment in segments)
            value.Append(segment.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(segment).Append(';');
        return Hex(value.ToString());
    }

    private static string Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static void Valid(FilterField field, bool ignoreCase)
    {
        if (ignoreCase)
            throw new NotSupportedException($"RedisVector does not support case-insensitive comparison on '{field.Path}'.");
        _ = PathHash(field.Path.Segments);
    }

    private static string Canonical(object value)
    {
        if (TryCanonical(value, out var canonical)) return canonical;
        throw new NotSupportedException($"RedisVector cannot encode filter value type '{value.GetType().FullName}'.");
    }

    private static bool TryCanonical(object? value, out string canonical)
    {
        switch (value)
        {
            case null:
                canonical = "null";
                return true;
            case string text:
                canonical = "string:" + text;
                return true;
            case bool boolean:
                canonical = boolean ? "bool:1" : "bool:0";
                return true;
            case sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal:
                if (TryDecimal(value, out var number))
                {
                    canonical = "number:" + number.ToString("G29", CultureInfo.InvariantCulture);
                    return true;
                }
                canonical = value is float single
                    ? "float:" + single.ToString("R", CultureInfo.InvariantCulture)
                    : "double:" + ((double)value).ToString("R", CultureInfo.InvariantCulture);
                return true;
            case Guid guid:
                canonical = "guid:" + guid.ToString("D");
                return true;
            case DateOnly date:
                canonical = "date:" + date.DayNumber.ToString(CultureInfo.InvariantCulture);
                return true;
            case TimeOnly time:
                canonical = "time:" + time.Ticks.ToString(CultureInfo.InvariantCulture);
                return true;
            case DateTime date:
                canonical = "datetime:" + date.Ticks.ToString(CultureInfo.InvariantCulture);
                return true;
            case DateTimeOffset date:
                canonical = "datetimeoffset:" + date.UtcTicks.ToString(CultureInfo.InvariantCulture);
                return true;
            case TimeSpan duration:
                canonical = "timespan:" + duration.Ticks.ToString(CultureInfo.InvariantCulture);
                return true;
            case byte[] bytes:
                canonical = "bytes:" + Convert.ToBase64String(bytes);
                return true;
            default:
                canonical = string.Empty;
                return false;
        }
    }

    private static bool TryDecimal(object value, out decimal number)
    {
        try
        {
            if (value is float floating && !float.IsFinite(floating) ||
                value is double precision && !double.IsFinite(precision))
            {
                number = default;
                return false;
            }
            number = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            return true;
        }
        catch (OverflowException)
        {
            number = default;
            return false;
        }
    }

    private const string Never = "@__koan_never__:{never}";
}

internal sealed record RedisVectorProjection(string Present, string Scalar, string Elements, string Sizes)
{
    internal static RedisVectorProjection Empty { get; } = new(string.Empty, string.Empty, string.Empty, string.Empty);
}
