using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using MongoDB.Bson;

namespace Koan.Data.Vector.Connector.MongoAtlasVector;

/// <summary>
/// One metadata node in both native forms Atlas needs: the <c>$search</c> filter used inside vector search and the
/// ordinary Mongo match used by scoped reads and deletes. Both are built from the same projection tokens, so they
/// cannot drift apart.
/// </summary>
internal sealed record MongoAtlasFilter(BsonDocument Search, BsonDocument Match)
{
    internal static MongoAtlasFilter True { get; } = new(
        new BsonDocument { ["exists"] = new BsonDocument("path", Infrastructure.Constants.Wire.Storage) },
        new BsonDocument());

    internal static MongoAtlasFilter False { get; } = new(
        SearchText(Infrastructure.Constants.Wire.Storage, "__koan_never_matches__"),
        new BsonDocument("_id", new BsonDocument("$exists", false)));

    internal static BsonDocument SearchText(string field, string token) => new("text", new BsonDocument
    {
        ["path"] = field,
        ["query"] = token
    });

    internal static MongoAtlasFilter All(IReadOnlyList<MongoAtlasFilter> operands)
    {
        if (operands.Count == 0) return True;
        if (operands.Count == 1) return operands[0];
        return new MongoAtlasFilter(
            new BsonDocument("compound", new BsonDocument("filter",
                new BsonArray(operands.Select(static operand => operand.Search)))),
            new BsonDocument("$and", new BsonArray(operands.Select(static operand => operand.Match))));
    }

    internal static MongoAtlasFilter Any(IReadOnlyList<MongoAtlasFilter> operands)
    {
        if (operands.Count == 0) return False;
        if (operands.Count == 1) return operands[0];
        return new MongoAtlasFilter(
            new BsonDocument("compound", new BsonDocument
            {
                ["should"] = new BsonArray(operands.Select(static operand => operand.Search)),
                ["minimumShouldMatch"] = 1
            }),
            new BsonDocument("$or", new BsonArray(operands.Select(static operand => operand.Match))));
    }

    internal static MongoAtlasFilter Negate(MongoAtlasFilter operand) => new(
        new BsonDocument("compound", new BsonDocument("mustNot", new BsonArray { operand.Search })),
        new BsonDocument("$nor", new BsonArray { operand.Match }));
}

/// <summary>
/// Lowers the neutral metadata algebra into stable, field-name-safe Atlas Search projection tokens and spells them
/// back as both Atlas Search filters and Mongo match predicates.
/// </summary>
internal sealed class MongoAtlasVectorSpelling : IFilterSpelling<MongoAtlasFilter>
{
    internal static readonly MongoAtlasVectorSpelling Instance = new();

    private MongoAtlasVectorSpelling()
    {
    }

    public FilterSupport Support { get; } = FilterSupport.Uniform(
        nestedPaths: true,
        ignoreCase: false,
        FilterOperator.Eq, FilterOperator.Ne,
        FilterOperator.Gt, FilterOperator.Gte, FilterOperator.Lt, FilterOperator.Lte,
        FilterOperator.In, FilterOperator.Nin,
        FilterOperator.Has, FilterOperator.HasAny, FilterOperator.HasAll, FilterOperator.HasNone,
        FilterOperator.Size, FilterOperator.Exists);

    public MongoAtlasFilter And(IReadOnlyList<MongoAtlasFilter> operands) => MongoAtlasFilter.All(operands);
    public MongoAtlasFilter Or(IReadOnlyList<MongoAtlasFilter> operands) => MongoAtlasFilter.Any(operands);
    public MongoAtlasFilter Not(MongoAtlasFilter operand) => MongoAtlasFilter.Negate(operand);

    public MongoAtlasFilter Eq(FilterField field, object? value, bool ignoreCase)
    {
        RejectIgnoreCase(field, ignoreCase);
        var key = Path(field.Path);
        return value is null
            ? Not(Present(key))
            : new MongoAtlasFilter(
                MongoAtlasFilter.SearchText(Infrastructure.Constants.Wire.Scalar, Token(key, value)),
                TokenMatch(Infrastructure.Constants.Wire.Scalar, Token(key, value)));
    }

    public MongoAtlasFilter Ne(FilterField field, object? value, bool ignoreCase) => Not(Eq(field, value, ignoreCase));

    public MongoAtlasFilter Gt(FilterField field, object? value) => Range(field, FilterOperator.Gt, "gt", "$gt", value);
    public MongoAtlasFilter Gte(FilterField field, object? value) => Range(field, FilterOperator.Gte, "gte", "$gte", value);
    public MongoAtlasFilter Lt(FilterField field, object? value) => Range(field, FilterOperator.Lt, "lt", "$lt", value);
    public MongoAtlasFilter Lte(FilterField field, object? value) => Range(field, FilterOperator.Lte, "lte", "$lte", value);

    public MongoAtlasFilter In(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
    {
        RejectIgnoreCase(field, ignoreCase);
        if (values.Count == 0) return MongoAtlasFilter.False;
        var key = Path(field.Path);
        return MongoAtlasFilter.Any(values.Select(value => new MongoAtlasFilter(
            MongoAtlasFilter.SearchText(Infrastructure.Constants.Wire.Scalar, Token(key, value)),
            TokenMatch(Infrastructure.Constants.Wire.Scalar, Token(key, value)))).ToArray());
    }

    public MongoAtlasFilter Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => Not(In(field, values, ignoreCase));

    public MongoAtlasFilter Has(FilterField field, object? value, bool ignoreCase)
    {
        RejectIgnoreCase(field, ignoreCase);
        var key = Path(field.Path);
        return new MongoAtlasFilter(
            MongoAtlasFilter.SearchText(Infrastructure.Constants.Wire.Elements, Token(key, value)),
            TokenMatch(Infrastructure.Constants.Wire.Elements, Token(key, value)));
    }

    public MongoAtlasFilter HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        RejectIgnoreCase(field, ignoreCase);
        if (values.Count == 0) return MongoAtlasFilter.False;
        var key = Path(field.Path);
        return MongoAtlasFilter.Any(values.Select(value => new MongoAtlasFilter(
            MongoAtlasFilter.SearchText(Infrastructure.Constants.Wire.Elements, Token(key, value)),
            TokenMatch(Infrastructure.Constants.Wire.Elements, Token(key, value)))).ToArray());
    }

    public MongoAtlasFilter HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        RejectIgnoreCase(field, ignoreCase);
        if (values.Count == 0) return MongoAtlasFilter.True;
        var key = Path(field.Path);
        return MongoAtlasFilter.All(values.Select(value => new MongoAtlasFilter(
            MongoAtlasFilter.SearchText(Infrastructure.Constants.Wire.Elements, Token(key, value)),
            TokenMatch(Infrastructure.Constants.Wire.Elements, Token(key, value)))).ToArray());
    }

    public MongoAtlasFilter HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => Not(HasAny(field, values, ignoreCase));

    public MongoAtlasFilter Size(FilterField field, int size)
    {
        var key = Path(field.Path);
        if (size < 0) return MongoAtlasFilter.False;
        var exact = new MongoAtlasFilter(
            MongoAtlasFilter.SearchText(Infrastructure.Constants.Wire.Scalar, SizeToken(key, size)),
            TokenMatch(Infrastructure.Constants.Wire.Scalar, SizeToken(key, size)));
        return size == 0 ? MongoAtlasFilter.Any([exact, Not(Present(key))]) : exact;
    }

    public MongoAtlasFilter Exists(FilterField field, bool exists)
    {
        var key = Path(field.Path);
        return exists ? Present(key) : Not(Present(key));
    }

    internal static Projection Project(DataObject? metadata)
    {
        var scalar = new BsonArray();
        var elements = new BsonArray();
        var present = new BsonArray();
        var numeric = new BsonDocument();
        var size = new BsonDocument();
        if (metadata is not null)
            Walk(metadata, [], scalar, elements, present, numeric, size);
        return new Projection(scalar, elements, present, numeric, size);
    }

    internal static string Path(FieldPath path)
    {
        if (path.Segments.Count == 0 || path.Segments.Any(string.IsNullOrWhiteSpace))
            throw Unsupported(null, path.ToString(), "an empty metadata path segment");
        return Path(path.Segments);
    }

    internal static string ValueToken(FieldPath field, object? value) => Token(Path(field), value);

    private static void Walk(
        DataObject data,
        IReadOnlyList<string> parent,
        BsonArray scalar,
        BsonArray elements,
        BsonArray present,
        BsonDocument numeric,
        BsonDocument size)
    {
        foreach (var property in data.Properties)
        {
            if (string.IsNullOrWhiteSpace(property.Name))
                throw Unsupported(null, property.Name, "an empty metadata path segment");
            var segments = new string[parent.Count + 1];
            for (var index = 0; index < parent.Count; index++) segments[index] = parent[index];
            segments[^1] = property.Name;
            ProjectValue(property.Value, segments, scalar, elements, present, numeric, size);
        }
    }

    private static void ProjectValue(
        object? value,
        IReadOnlyList<string> path,
        BsonArray scalar,
        BsonArray elements,
        BsonArray present,
        BsonDocument numeric,
        BsonDocument size)
    {
        if (value is null) return;
        var key = Path(path);
        present.Add(key);
        switch (value)
        {
            case DataArray array:
                size[key] = array.Items.Count;
                scalar.Add(SizeToken(key, array.Items.Count));
                foreach (var item in array.Items) elements.Add(Token(key, item));
                return;
            case DataObject child:
                size[key] = 0;
                scalar.Add(SizeToken(key, 0));
                Walk(child, path, scalar, elements, present, numeric, size);
                return;
            default:
                scalar.Add(Token(key, value));
                scalar.Add(SizeToken(key, 0));
                size[key] = 0;
                if (TryNumber(value, out var number)) numeric[key] = number;
                return;
        }
    }

    private static MongoAtlasFilter Range(FilterField field, FilterOperator operation, string searchName, string matchName, object? value)
    {
        var key = Path(field.Path);
        if (value is null) return MongoAtlasFilter.False;
        if (!TryNumber(value, out var number))
            throw Unsupported(operation, field.Path.ToString(),
                $"ordered comparison value type '{value.GetType().FullName}'");
        return new MongoAtlasFilter(
            new BsonDocument("range", new BsonDocument
            {
                ["path"] = Infrastructure.Constants.Wire.Numeric + "." + key,
                [searchName] = number
            }),
            new BsonDocument
            {
                [Infrastructure.Constants.Wire.Numeric + "." + key] = new BsonDocument(matchName, number)
            });
    }

    private static MongoAtlasFilter Present(string key) => new(
        MongoAtlasFilter.SearchText(Infrastructure.Constants.Wire.Present, key),
        TokenMatch(Infrastructure.Constants.Wire.Present, key));

    private static BsonDocument TokenMatch(string field, string token) => new(field, token);

    private static void RejectIgnoreCase(FilterField field, bool ignoreCase)
    {
        if (ignoreCase)
            throw Unsupported(null, field.Path.ToString(), "case-insensitive comparison");
    }

    private static string Path(IReadOnlyList<string> segments)
    {
        var bytes = Encoding.UTF8.GetBytes(string.Join('\u001f', segments));
        return "f_" + Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static string SizeToken(string path, int size) =>
        HashedToken(path, "size", size.ToString(CultureInfo.InvariantCulture));

    private static string Token(string path, object? value) =>
        HashedToken(path, "value", Canonical(value));

    private static string HashedToken(string path, string kind, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(path + "\u001e" + kind + "\u001e" + value);
        return "t_" + Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static string Canonical(object? value) => value switch
    {
        null => "z",
        string text => "s:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)),
        bool boolean => boolean ? "b:1" : "b:0",
        Guid guid => "g:" + guid.ToString("D"),
        DateOnly date => "d:" + date.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly time => "t:" + time.ToString("O", CultureInfo.InvariantCulture),
        DateTime date => "dt:" + date.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset date => "dto:" + date.ToString("O", CultureInfo.InvariantCulture),
        TimeSpan duration => "ts:" + duration.ToString("c", CultureInfo.InvariantCulture),
        byte[] bytes => "x:" + Convert.ToBase64String(bytes),
        DataObject or DataArray => throw Unsupported(null, null, "object/array equality value"),
        _ when TryDecimal(value, out var number) => "n:" + number.ToString("G29", CultureInfo.InvariantCulture),
        _ => throw Unsupported(null, null, $"metadata value type '{value.GetType().FullName}'")
    };

    private static bool TryNumber(object? value, out BsonValue number)
    {
        if (!TryDecimal(value, out var decimalValue))
        {
            number = BsonNull.Value;
            return false;
        }
        var asDouble = (double)decimalValue;
        if (!double.IsFinite(asDouble))
        {
            number = BsonNull.Value;
            return false;
        }
        number = new BsonDouble(asDouble);
        return true;
    }

    private static bool TryDecimal(object? value, out decimal number)
    {
        try
        {
            switch (value)
            {
                case sbyte or byte or short or ushort or int or uint or long or ulong:
                    number = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                    return true;
                case float single when float.IsFinite(single):
                    number = (decimal)single;
                    return true;
                case double @double when double.IsFinite(@double):
                    number = (decimal)@double;
                    return true;
                case decimal valueDecimal:
                    number = valueDecimal;
                    return true;
                default:
                    number = default;
                    return false;
            }
        }
        catch (OverflowException)
        {
            number = default;
            return false;
        }
    }

    private static VectorFilterUnsupportedException Unsupported(
        FilterOperator? operation,
        string? field,
        string detail) => new(
            Infrastructure.Constants.Provider.Name,
            operation,
            field,
            $"MongoAtlasVector cannot faithfully push {detail}. Narrow the filter or select an adapter that declares it.");

    internal sealed record Projection(
        BsonArray Scalar,
        BsonArray Elements,
        BsonArray Present,
        BsonDocument Numeric,
        BsonDocument Size);
}
