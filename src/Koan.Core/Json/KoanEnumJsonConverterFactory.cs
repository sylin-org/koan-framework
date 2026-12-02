using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Koan.Core.Json;

/// <summary>
/// Serializes and deserializes enums using declared member names, <see cref="JsonStringEnumMemberNameAttribute"/>,
/// <see cref="EnumMemberAttribute"/>, and comma-separated <see cref="FlagsAttribute"/> combinations.
/// Always emits strings on write and rejects unnamed enum values with <see cref="JsonException"/>.
/// </summary>
public sealed class KoanEnumJsonConverterFactory : JsonConverterFactory
{
    public KoanEnumJsonConverterFactory(bool allowIntegerValues = false)
    {
        AllowIntegerValues = allowIntegerValues;
    }

    public bool AllowIntegerValues { get; }

    public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

    // ARCH-0150: one non-generic converter per enum type. System.Text.Json casts a JsonConverter<object> to the
    // requested enum (and returns it directly for Nullable<TEnum>), so no generic type closes over an enum value
    // type at runtime and NativeAOT never needs native code for it.
    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        if (!typeToConvert.IsEnum)
            throw new ArgumentException("An enum type is required.", nameof(typeToConvert));
        return new KoanEnumJsonConverter(typeToConvert, AllowIntegerValues);
    }

    /// <summary>Formats an enum value using its wire name or comma-separated flag names; throws <see cref="JsonException"/> if unnamed.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static string FormatValue(Enum value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return EnumNameMap.For(value.GetType()).Format(value);
    }

    /// <summary>Parses a wire enum name or flag combination; rejects numeric strings and unknown names with <see cref="JsonException"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static object ParseValue(string value, Type enumType)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(enumType);
        if (!enumType.IsEnum) throw new ArgumentException("An enum type is required.", nameof(enumType));
        return EnumNameMap.For(enumType).Parse(value, allowIntegerStrings: false);
    }

    private sealed class KoanEnumJsonConverter : JsonConverter<object>
    {
        private readonly Type _enumType;
        private readonly bool _allowIntegerValues;
        private readonly EnumNameMap _map;

        public KoanEnumJsonConverter(Type enumType, bool allowIntegerValues)
        {
            _enumType = enumType;
            _allowIntegerValues = allowIntegerValues;
            _map = EnumNameMap.For(enumType);
        }

        public override bool CanConvert(Type typeToConvert)
            => typeToConvert == _enumType || Nullable.GetUnderlyingType(typeToConvert) == _enumType;

        public override object Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.String:
                {
                    var text = reader.GetString();
                    if (string.IsNullOrWhiteSpace(text))
                        throw new JsonException($"Cannot convert empty string to enum '{_enumType.FullName}'.");
                    return _map.Parse(text, allowIntegerStrings: false);
                }
                case JsonTokenType.Number when _allowIntegerValues:
                {
                    var numeric = ReadNumericValue(ref reader, _map.UnderlyingType, _enumType);
                    return Enum.ToObject(_enumType, numeric);
                }
                case JsonTokenType.Number:
                    throw new JsonException($"Integer value is not allowed for enum '{_enumType.FullName}'.");
                default:
                    throw new JsonException($"Unexpected token '{reader.TokenType}' when reading enum '{_enumType.FullName}'.");
            }
        }

        public override void Write(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
            => writer.WriteStringValue(_map.Format(AsEnum(value)));

        public override object ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var text = reader.GetString();
            if (string.IsNullOrWhiteSpace(text))
                throw new JsonException($"Cannot convert empty property name to enum '{_enumType.FullName}'.");
            return _map.Parse(text, allowIntegerStrings: _allowIntegerValues);
        }

        public override void WriteAsPropertyName(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
            => writer.WritePropertyName(_map.Format(AsEnum(value)));

        private Enum AsEnum(object value)
            => value is Enum typed && typed.GetType() == _enumType
                ? typed
                : throw new JsonException($"Value of type '{value.GetType().FullName}' cannot be written as enum '{_enumType.FullName}'.");

        private static object ReadNumericValue(ref Utf8JsonReader reader, Type underlyingType, Type enumType)
        {
            if (underlyingType == typeof(int) && reader.TryGetInt32(out var i32)) return i32;
            if (underlyingType == typeof(uint) && reader.TryGetUInt32(out var u32)) return u32;
            if (underlyingType == typeof(long) && reader.TryGetInt64(out var i64)) return i64;
            if (underlyingType == typeof(ulong) && reader.TryGetUInt64(out var u64)) return u64;
            if (underlyingType == typeof(short) && reader.TryGetInt16(out var i16)) return i16;
            if (underlyingType == typeof(ushort) && reader.TryGetUInt16(out var u16)) return u16;
            if (underlyingType == typeof(sbyte) && reader.TryGetSByte(out var i8)) return i8;
            if (underlyingType == typeof(byte) && reader.TryGetByte(out var u8)) return u8;
            throw new JsonException($"Numeric token cannot be converted to underlying type '{underlyingType.Name}' of enum '{enumType.FullName}'.");
        }
    }

    private sealed class EnumNameMap
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, EnumNameMap> Cache = new();

        private readonly Type _enumType;
        private readonly bool _isFlags;
        private readonly bool _isSigned;
        private readonly Dictionary<string, object> _nameToValue;
        private readonly Dictionary<ulong, string> _exactNames;
        private readonly (ulong Bits, string Name)[] _flagEntries;

        public Type UnderlyingType { get; }

        public static EnumNameMap For(Type enumType) => Cache.GetOrAdd(enumType, static t => new EnumNameMap(t));

        private EnumNameMap(Type enumType)
        {
            _enumType = enumType;
            UnderlyingType = Enum.GetUnderlyingType(enumType);
            _isFlags = enumType.IsDefined(typeof(FlagsAttribute), inherit: false);
            _isSigned = UnderlyingType == typeof(sbyte) || UnderlyingType == typeof(short) ||
                        UnderlyingType == typeof(int) || UnderlyingType == typeof(long);

            _nameToValue = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            _exactNames = new Dictionary<ulong, string>();
            var flagEntries = new List<(ulong Bits, string Name)>();

            foreach (var field in enumType.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var enumValue = field.GetValue(null)!;
                var bits = ToUInt64(enumValue, _isSigned);
                var wireName = ResolveWireName(field);

                _nameToValue.TryAdd(wireName, enumValue);
                if (!string.Equals(wireName, field.Name, StringComparison.OrdinalIgnoreCase))
                    _nameToValue.TryAdd(field.Name, enumValue);

                _exactNames.TryAdd(bits, wireName);
                if (bits != 0)
                    flagEntries.Add((bits, wireName));
            }

            // Greedy descending order by population count then magnitude matches Enum.ToString("G") for [Flags].
            flagEntries.Sort(static (a, b) =>
            {
                var popCmp = System.Numerics.BitOperations.PopCount(b.Bits).CompareTo(System.Numerics.BitOperations.PopCount(a.Bits));
                return popCmp != 0 ? popCmp : b.Bits.CompareTo(a.Bits);
            });
            _flagEntries = flagEntries.ToArray();
        }

        public string Format(Enum value)
        {
            var bits = ToUInt64(value, _isSigned);

            if (!_isFlags)
            {
                if (_exactNames.TryGetValue(bits, out var exact))
                    return exact;
                throw new JsonException($"Value '{value}' is not a named member of enum '{_enumType.FullName}'.");
            }

            if (bits == 0)
            {
                if (_exactNames.TryGetValue(0, out var zeroName))
                    return zeroName;
                throw new JsonException($"Value '{value}' is not a named member of flags enum '{_enumType.FullName}'.");
            }

            if (_exactNames.TryGetValue(bits, out var combinedName))
                return combinedName;

            var remaining = bits;
            var parts = new List<string>();
            foreach (var (flagBits, flagName) in _flagEntries)
            {
                if ((remaining & flagBits) == flagBits)
                {
                    parts.Add(flagName);
                    remaining &= ~flagBits;
                    if (remaining == 0) break;
                }
            }

            if (remaining != 0 || parts.Count == 0)
                throw new JsonException($"Value '{value}' contains unnamed bits for flags enum '{_enumType.FullName}'.");

            // Restore ascending flag order for canonical comma-separated output (matches .NET Enum.ToString("G"))
            parts.Reverse();
            return string.Join(", ", parts);
        }

        public object Parse(string text, bool allowIntegerStrings)
        {
            var trimmed = text.Trim();
            if (trimmed.Length == 0)
                throw new JsonException($"Cannot convert empty string to enum '{_enumType.FullName}'.");

            if (_nameToValue.TryGetValue(trimmed, out var direct))
                return direct;

            if (_isFlags && trimmed.Contains(','))
            {
                ulong combined = 0;
                foreach (var segment in trimmed.Split(','))
                {
                    var token = segment.Trim();
                    if (token.Length == 0 || !_nameToValue.TryGetValue(token, out var part))
                        throw new JsonException($"Requested value '{text}' was not found in enum '{_enumType.FullName}'.");
                    combined |= ToUInt64(part, _isSigned);
                }

                return FromUInt64(combined);
            }

            if (allowIntegerStrings && long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInt))
                return Enum.ToObject(_enumType, parsedInt);

            throw new JsonException($"Requested value '{text}' was not found in enum '{_enumType.FullName}'.");
        }

        private object FromUInt64(ulong bits) => _isSigned
            ? Enum.ToObject(_enumType, unchecked((long)bits))
            : Enum.ToObject(_enumType, bits);

        private static ulong ToUInt64(object value, bool isSigned) => isSigned
            ? unchecked((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture))
            : Convert.ToUInt64(value, CultureInfo.InvariantCulture);

        private static string ResolveWireName(FieldInfo field)
        {
            if (field.GetCustomAttribute<JsonStringEnumMemberNameAttribute>(inherit: false) is { Name.Length: > 0 } stj)
                return stj.Name;
            if (field.GetCustomAttribute<EnumMemberAttribute>(inherit: false) is { Value.Length: > 0 } em)
                return em.Value;
            return field.Name;
        }
    }
}
