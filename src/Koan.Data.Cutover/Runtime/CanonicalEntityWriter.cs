using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.Data.Core.Polymorphism;

namespace Koan.Data.Cutover.Runtime;

internal static class CanonicalEntityWriter
{
    /// <summary>
    /// The Entity document options plus one rule: a DateTime of Kind Unspecified is a UTC wall clock (Koan never assumes
    /// a zone), so it canonicalizes as the same ticks in UTC and equals the value a BSON date reads back. Strings and
    /// every other value compare exactly as before.
    /// </summary>
    private static readonly JsonSerializerOptions CanonicalOptions = CreateCanonicalOptions();

    private static JsonSerializerOptions CreateCanonicalOptions()
        => EntityJsonSerialization.CreateOptions(converters: new JsonConverter[] { new UnspecifiedAsUtcDateTimeConverter() });

    private sealed class UnspecifiedAsUtcDateTimeConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetDateTime();

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
                : value);
    }

    internal static JsonNode Serialize(object entity)
    {
        var utf8 = JsonSerializer.SerializeToUtf8Bytes(entity, entity.GetType(), CanonicalOptions);
        return JsonNode.Parse(utf8, new JsonNodeOptions { PropertyNameCaseInsensitive = false })
            ?? throw new InvalidDataException(
                $"Canonical Entity serialization produced no document for '{entity.GetType().FullName}'.");
    }

    internal static byte[] Write(string rootIdentity, object entity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootIdentity);
        ArgumentNullException.ThrowIfNull(entity);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        WriteString(writer, "koan-data-cutover-v1");
        WriteString(writer, rootIdentity);
        WriteString(writer, EntityTypeCatalog.TypeId(entity.GetType()));
        WriteNode(writer, Serialize(entity));
        writer.Flush();
        return stream.ToArray();
    }

    private static void WriteNode(BinaryWriter writer, JsonNode? node)
    {
        switch (node)
        {
            case null:
                writer.Write((byte)0);
                return;
            case JsonObject value:
                writer.Write((byte)1);
                var properties = value.OrderBy(static property => property.Key, StringComparer.Ordinal).ToArray();
                writer.Write(properties.Length);
                foreach (var property in properties)
                {
                    WriteString(writer, property.Key);
                    WriteNode(writer, property.Value);
                }
                return;
            case JsonArray value:
                writer.Write((byte)2);
                writer.Write(value.Count);
                foreach (var item in value) WriteNode(writer, item);
                return;
            case JsonValue value:
                WriteJsonValue(writer, value);
                return;
            default:
                throw new InvalidDataException($"Unsupported canonical Entity node '{node.GetType().Name}'.");
        }
    }

    private static void WriteJsonValue(BinaryWriter writer, JsonValue value)
    {
        if (value.GetValueKind() is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            writer.Write((byte)0);
            return;
        }

        if (value.TryGetValue<JsonElement>(out var element))
        {
            WriteJsonElement(writer, element);
            return;
        }

        WriteClrValue(writer, value.GetValue<object>());
    }

    private static void WriteJsonElement(BinaryWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Null or JsonValueKind.Undefined:
                writer.Write((byte)0);
                return;
            case JsonValueKind.Object:
                writer.Write((byte)1);
                var properties = element.EnumerateObject()
                    .OrderBy(static property => property.Name, StringComparer.Ordinal)
                    .ToArray();
                writer.Write(properties.Length);
                foreach (var property in properties)
                {
                    WriteString(writer, property.Name);
                    WriteJsonElement(writer, property.Value);
                }
                return;
            case JsonValueKind.Array:
                writer.Write((byte)2);
                writer.Write(element.GetArrayLength());
                foreach (var item in element.EnumerateArray()) WriteJsonElement(writer, item);
                return;
            case JsonValueKind.True or JsonValueKind.False:
                writer.Write((byte)3);
                writer.Write(element.GetBoolean());
                return;
            case JsonValueKind.String:
                writer.Write((byte)13);
                WriteString(writer, element.GetString() ?? string.Empty);
                return;
            case JsonValueKind.Number:
                if (element.TryGetInt64(out var int64Value))
                {
                    writer.Write((byte)14);
                    WriteString(writer, "Integer");
                    WriteString(writer, int64Value.ToString(CultureInfo.InvariantCulture));
                    return;
                }
                if (element.TryGetUInt64(out var uint64Value))
                {
                    writer.Write((byte)14);
                    WriteString(writer, "Integer");
                    WriteString(writer, uint64Value.ToString(CultureInfo.InvariantCulture));
                    return;
                }
                if (element.TryGetDecimal(out var decValue))
                {
                    writer.Write((byte)7);
                    WriteString(writer, decValue.ToString("G29", CultureInfo.InvariantCulture));
                    return;
                }
                if (element.TryGetDouble(out var dblValue))
                {
                    writer.Write((byte)8);
                    WriteString(writer, dblValue.ToString("R", CultureInfo.InvariantCulture));
                    return;
                }
                writer.Write((byte)14);
                WriteString(writer, "Number");
                WriteString(writer, element.GetRawText());
                return;
            default:
                throw new InvalidDataException($"Unsupported canonical Entity element '{element.ValueKind}'.");
        }
    }

    private static void WriteClrValue(BinaryWriter writer, object? raw)
    {
        if (raw is null)
        {
            writer.Write((byte)0);
            return;
        }

        switch (raw)
        {
            case JsonElement element:
                WriteJsonElement(writer, element);
                return;
            case bool boolean:
                writer.Write((byte)3);
                writer.Write(boolean);
                return;
            case byte[] bytes:
                writer.Write((byte)4);
                writer.Write(bytes.Length);
                writer.Write(bytes);
                return;
            case DateTime dateTime:
                writer.Write((byte)5);
                WriteString(writer, dateTime.ToString("O", CultureInfo.InvariantCulture));
                return;
            case DateTimeOffset dateTimeOffset:
                writer.Write((byte)6);
                WriteString(writer, dateTimeOffset.ToString("O", CultureInfo.InvariantCulture));
                return;
            case decimal number:
                writer.Write((byte)7);
                WriteString(writer, number.ToString("G29", CultureInfo.InvariantCulture));
                return;
            case double number:
                writer.Write((byte)8);
                WriteString(writer, number.ToString("R", CultureInfo.InvariantCulture));
                return;
            case float number:
                writer.Write((byte)9);
                WriteString(writer, number.ToString("R", CultureInfo.InvariantCulture));
                return;
            case Guid guid:
                writer.Write((byte)10);
                WriteString(writer, guid.ToString("D"));
                return;
            case TimeSpan duration:
                writer.Write((byte)11);
                WriteString(writer, duration.ToString("c", CultureInfo.InvariantCulture));
                return;
            case Uri uri:
                writer.Write((byte)12);
                WriteString(writer, uri.OriginalString);
                return;
            case string text:
                writer.Write((byte)13);
                WriteString(writer, text);
                return;
            case sbyte or byte or short or ushort or int or uint or long or ulong:
                writer.Write((byte)14);
                WriteString(writer, "Integer");
                WriteString(writer, ((IFormattable)raw).ToString(null, CultureInfo.InvariantCulture) ?? string.Empty);
                return;
            case IFormattable formattable:
                writer.Write((byte)14);
                WriteString(writer, raw.GetType().Name);
                WriteString(writer, formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty);
                return;
            default:
                writer.Write((byte)15);
                WriteString(writer, raw.GetType().Name);
                WriteString(writer, Convert.ToString(raw, CultureInfo.InvariantCulture) ?? string.Empty);
                return;
        }
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }
}

internal sealed class LogicalDigest : IDisposable
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long _count;
    private bool _finished;
    private bool _disposed;

    internal long Count => _count;

    internal void Append(byte[] record)
    {
        ObjectDisposedException.ThrowIf(_finished || _disposed, this);
        Span<byte> length = stackalloc byte[sizeof(int)];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, record.Length);
        _hash.AppendData(length);
        _hash.AppendData(record);
        _count = checked(_count + 1L);
    }

    internal string Finish()
    {
        ObjectDisposedException.ThrowIf(_finished || _disposed, this);
        _finished = true;
        return Convert.ToHexString(_hash.GetHashAndReset()).ToLowerInvariant();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _hash.Dispose();
    }
}
