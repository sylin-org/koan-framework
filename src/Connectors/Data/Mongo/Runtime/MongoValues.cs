using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using MongoDB.Bson;

namespace Koan.Data.Connector.Mongo.Runtime;

internal static class MongoValues
{
    public static string Path(PhysicalPath path) =>
        path.IsNested ? $"{path.Name}.{string.Join('.', path.Segments)}" : path.Name;

    public static BsonValue FromJsonNode(JsonNode? node) => node switch
    {
        null => BsonNull.Value,
        JsonObject obj => FromJsonObject(obj),
        JsonArray arr => new BsonArray(arr.Select(FromJsonNode)),
        JsonValue val => FromJsonValue(val),
        _ => new BsonString(node.ToJsonString())
    };

    private static BsonDocument FromJsonObject(JsonObject obj)
    {
        var doc = new BsonDocument();
        foreach (var kvp in obj)
            doc[kvp.Key] = FromJsonNode(kvp.Value);
        return doc;
    }

    /// <summary>
    /// A DateTime of Kind Unspecified is a UTC wall clock (Koan never assumes a zone), so it is stamped Utc rather than
    /// converted through the process-local zone.
    /// </summary>
    internal static BsonDateTime ToBsonDate(DateTime value)
        => new(value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime());

    private static BsonValue FromJsonValue(JsonValue val)
    {
        if (val.TryGetValue<JsonElement>(out var element))
            return FromJsonElement(element);

        if (val.TryGetValue<DateTimeOffset>(out var dto))
            return new BsonDateTime(dto.UtcDateTime);
        if (val.TryGetValue<DateTime>(out var dt))
            return ToBsonDate(dt);
        if (val.TryGetValue<TimeSpan>(out var ts))
            return new BsonInt64(ts.Ticks);
        if (val.TryGetValue<byte[]>(out var bytes))
            return new BsonBinaryData(bytes);
        if (val.TryGetValue<Guid>(out var guid))
            return new BsonString(guid.ToString("D"));
        if (val.TryGetValue<Uri>(out var uri))
            return new BsonString(uri.OriginalString);

        return val.GetValueKind() switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => BsonNull.Value,
            JsonValueKind.True => BsonBoolean.True,
            JsonValueKind.False => BsonBoolean.False,
            JsonValueKind.String => new BsonString(
                val.TryGetValue<string>(out var s) ? s
                : val.ToString()),
            JsonValueKind.Number => val.TryGetValue<int>(out var i32) ? new BsonInt32(i32)
                : val.TryGetValue<long>(out var i64) ? new BsonInt64(i64)
                : val.TryGetValue<uint>(out var u32) ? (u32 <= int.MaxValue ? new BsonInt32((int)u32) : new BsonInt64(u32))
                : val.TryGetValue<ulong>(out var u64) ? (u64 <= long.MaxValue ? new BsonInt64((long)u64) : new BsonString(u64.ToString(CultureInfo.InvariantCulture)))
                : val.TryGetValue<decimal>(out var dec) ? new BsonDecimal128(dec)
                : new BsonDouble(val.GetValue<double>()),
            _ => new BsonString(val.ToJsonString())
        };
    }

    public static BsonValue FromJsonElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => BsonNull.Value,
        JsonValueKind.True => BsonBoolean.True,
        JsonValueKind.False => BsonBoolean.False,
        JsonValueKind.Number => element.TryGetInt32(out var i32) ? new BsonInt32(i32)
            : element.TryGetInt64(out var i64) ? new BsonInt64(i64)
            : element.TryGetDecimal(out var dec) ? new BsonDecimal128(dec)
            : new BsonDouble(element.GetDouble()),
        JsonValueKind.String => new BsonString(element.GetString()!),
        JsonValueKind.Array => new BsonArray(element.EnumerateArray().Select(FromJsonElement)),
        JsonValueKind.Object => FromJsonObjectElement(element),
        _ => new BsonString(element.GetRawText())
    };

    private static BsonDocument FromJsonObjectElement(JsonElement element)
    {
        var doc = new BsonDocument();
        foreach (var prop in element.EnumerateObject())
            doc[prop.Name] = FromJsonElement(prop.Value);
        return doc;
    }

    public static JsonNode? ToJsonNode(BsonValue value)
    {
        if (value.IsBsonNull) return null;
        return value.BsonType switch
        {
            BsonType.Document => ToJsonObject(value.AsBsonDocument),
            BsonType.Array => new JsonArray(value.AsBsonArray.Select(ToJsonNode).ToArray()),
            BsonType.Boolean => JsonValue.Create(value.AsBoolean),
            BsonType.Int32 => JsonValue.Create(value.AsInt32),
            BsonType.Int64 => JsonValue.Create(value.AsInt64),
            BsonType.Double => JsonValue.Create(value.AsDouble),
            BsonType.Decimal128 => Decimal(value.AsDecimal128) is decimal dec
                ? JsonValue.Create(dec)
                : JsonValue.Create(value.AsDecimal128.ToString()),
            BsonType.Binary => JsonValue.Create(Convert.ToBase64String(value.AsBsonBinaryData.Bytes)),
            BsonType.DateTime => JsonValue.Create(
                ComparableScalarEncoding.Format(new DateTimeOffset(value.ToUniversalTime(), TimeSpan.Zero))),
            BsonType.ObjectId => JsonValue.Create(value.AsObjectId.ToString()),
            BsonType.Timestamp => JsonValue.Create(value.AsBsonTimestamp.Value),
            BsonType.RegularExpression => JsonValue.Create(value.AsBsonRegularExpression.Pattern),
            BsonType.String => JsonValue.Create(value.AsString),
            _ => JsonValue.Create(value.ToString())
        };
    }

    private static JsonObject ToJsonObject(BsonDocument doc)
    {
        var obj = new JsonObject();
        foreach (var element in doc)
            obj[element.Name] = ToJsonNode(element.Value);
        return obj;
    }

    public static BsonValue FromNeutral(object? value) => value switch
    {
        null => BsonNull.Value,
        BsonValue bson => bson,
        JsonNode node => FromJsonNode(node),
        JsonElement element => FromJsonElement(element),
        DataObject data => new BsonDocument(data.Properties.Select(property =>
            new BsonElement(property.Name, FromNeutral(property.Value)))),
        DataArray data => new BsonArray(data.Items.Select(FromNeutral)),
        string text => new BsonString(text),
        char character => new BsonString(character.ToString()),
        bool flag => new BsonBoolean(flag),
        byte number => new BsonInt32(number),
        sbyte number => new BsonInt32(number),
        short number => new BsonInt32(number),
        ushort number => new BsonInt32(number),
        int number => new BsonInt32(number),
        uint number when number <= int.MaxValue => new BsonInt32((int)number),
        uint number => new BsonInt64(number),
        long number => new BsonInt64(number),
        ulong number when number <= long.MaxValue => new BsonInt64((long)number),
        ulong number => new BsonString(number.ToString(CultureInfo.InvariantCulture)),
        float number => new BsonDouble(number),
        double number => new BsonDouble(number),
        decimal number => new BsonDecimal128(number),
        Guid guid => new BsonString(guid.ToString("D")),
        DateTime dateTime => ToBsonDate(dateTime),
        DateTimeOffset dateTimeOffset => new BsonDateTime(dateTimeOffset.UtcDateTime),
        DateOnly dateOnly => new BsonString(dateOnly.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        TimeOnly timeOnly => new BsonString(timeOnly.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture)),
        TimeSpan timeSpan => new BsonInt64(timeSpan.Ticks),
        byte[] bytes => new BsonBinaryData(bytes),
        Enum enumeration => new BsonString(EnumStorageEncoding.Format(enumeration)),
        IEnumerable<object?> values => new BsonArray(values.Select(FromNeutral)),
        System.Collections.IEnumerable values => new BsonArray(values.Cast<object?>().Select(FromNeutral)),
        _ => BsonValue.Create(value)
    };

    public static object? ToNeutral(BsonValue value)
    {
        if (value.IsBsonNull) return null;
        return value.BsonType switch
        {
            BsonType.Document => new DataObject(value.AsBsonDocument.Select(element =>
                new DataProperty(element.Name, ToNeutral(element.Value)))),
            BsonType.Array => new DataArray(value.AsBsonArray.Select(ToNeutral)),
            BsonType.Boolean => value.AsBoolean,
            BsonType.Int32 => value.AsInt32,
            BsonType.Int64 => value.AsInt64,
            BsonType.Double => value.AsDouble,
            BsonType.Decimal128 => Decimal(value.AsDecimal128),
            BsonType.String => value.AsString,
            BsonType.Binary => value.AsBsonBinaryData.Bytes.ToArray(),
            BsonType.DateTime => value.ToUniversalTime(),
            BsonType.ObjectId => value.AsObjectId.ToString(),
            BsonType.Timestamp => value.AsBsonTimestamp.Value,
            BsonType.RegularExpression => value.AsBsonRegularExpression.Pattern,
            _ => value.ToString()
        };
    }

    public static void Set(BsonDocument document, PhysicalPath path, BsonValue value)
    {
        var current = document;
        foreach (var segment in path.Segments.Prepend(path.Name).SkipLast(1))
        {
            if (!current.TryGetValue(segment, out var nested) || !nested.IsBsonDocument)
            {
                var created = new BsonDocument();
                current[segment] = created;
                current = created;
            }
            else current = nested.AsBsonDocument;
        }
        current[path.Segments.Count == 0 ? path.Name : path.Segments[^1]] = value;
    }

    public static bool TryGet(BsonDocument document, PhysicalPath path, out BsonValue value)
    {
        BsonValue current = document;
        foreach (var segment in path.Segments.Prepend(path.Name))
        {
            if (!current.IsBsonDocument || !current.AsBsonDocument.TryGetValue(segment, out current!))
            {
                value = BsonNull.Value;
                return false;
            }
        }
        value = current;
        return true;
    }

    private static object Decimal(Decimal128 value) =>
        decimal.TryParse(value.ToString(), NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : value.ToString();
}
