using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Data.Abstractions;
using Koan.Data.Core;

namespace Koan.Data.Relational.Mapping;

/// <summary>
/// The automatic codecs the Columns layout chooses from (CLR type x column family, 03a section 7). Each is constructed
/// with the exact property type, so its <see cref="IDataMappingCodec.LogicalType"/> equals the binding's logical type.
///
/// <para>No message here carries the physical value, and no codec failure keeps an inner exception: an inner
/// message reaches <c>ToString()</c>, and so every log that records the exception (04 section 2).</para>
/// </summary>
internal static class RelationalColumnCodecIds
{
    /// <summary>bool on an integer column: true 1, false 0.</summary>
    internal const string BoolInteger = "koan.relational.columns.bool-integer.v1";

    /// <summary>An enum on an integer or decimal column, through its underlying type.</summary>
    internal const string EnumInteger = "koan.relational.columns.enum-integer.v1";

    /// <summary>A Guid on a text column on a store whose driver writes no canonical text form (lower "D").</summary>
    internal const string GuidText = "koan.relational.columns.guid-text.v1";

    /// <summary>A DateTime on a timestamp-with-zone column on a store that binds only UTC.</summary>
    internal const string DateTimeUtc = "koan.relational.columns.datetime-utc.v1";

    /// <summary>A DateTimeOffset on a timestamp-with-zone column on a store that binds only offset zero.</summary>
    internal const string DateTimeOffsetUtc = "koan.relational.columns.dto-utc.v1";

    /// <summary>A DateOnly on a date or timestamp column.</summary>
    internal const string DateOnlyDateTime = "koan.relational.columns.dateonly-datetime.v1";

    /// <summary>A TimeOnly on a time column.</summary>
    internal const string TimeOnlyTimeSpan = "koan.relational.columns.timeonly-timespan.v1";

    /// <summary>A complex or collection value held as JSON text the store cannot query.</summary>
    internal const string JsonText = "koan.relational.columns.json-text.v1";
}

/// <summary>Null handling every automatic codec shares: null encodes to null; null decodes only into a nullable type.</summary>
internal static class RelationalColumnCodecNulls
{
    internal const string NullNotAccepted = "The column value is NULL and the property does not accept null.";

    internal static bool AcceptsNull(Type logicalType) =>
        !logicalType.IsValueType || Nullable.GetUnderlyingType(logicalType) is not null;

    internal static object? DecodeNull(Type logicalType) =>
        AcceptsNull(logicalType) ? null : throw new InvalidCastException(NullNotAccepted);
}

/// <summary>
/// <c>bool-integer</c>: true 1L, false 0L; decodes 0 and 1, refuses anything else with
/// <see cref="StoredValueDecodeException"/> (T3b), whose message is a constant.
/// </summary>
internal sealed class RelationalBoolIntegerCodec(Type logicalType) : IDataMappingCodec
{
    internal const string NotBoolean = "The column value is not a boolean (0/1).";

    public string Id => RelationalColumnCodecIds.BoolInteger;
    public Type LogicalType { get; } = logicalType;
    public Type PhysicalType => typeof(long);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) => logical switch
    {
        null => null,
        bool value => value ? 1L : 0L,
        _ => throw new InvalidCastException(NotBoolean)
    };

    public object? Decode(object? physical)
    {
        if (physical is null or DBNull) return RelationalColumnCodecNulls.DecodeNull(LogicalType);
        if (physical is bool flag) return flag;
        long number;
        try { number = Convert.ToInt64(physical, CultureInfo.InvariantCulture); }
        catch (Exception error) when (error is OverflowException or FormatException or InvalidCastException)
        {
            // No inner exception: .NET's FormatException quotes its input.
            throw new StoredValueDecodeException(physical);
        }
        return number switch
        {
            0L => false,
            1L => true,
            _ => throw new StoredValueDecodeException(physical)
        };
    }
}

/// <summary>
/// <c>enum-integer</c> (trap 9): encodes through <see cref="Convert.ToInt64(object, IFormatProvider)"/>; decodes by
/// converting to the enum's underlying type first, because <see cref="Enum.IsDefined(Type, object)"/> throws for a
/// boxed value of another integral type (a driver <c>long</c> for an <c>int</c> enum). A value that is not a defined
/// member decodes as the declared fallback when there is one (<c>[Stored(Fallback = ...)]</c>, T3b), else throws
/// <see cref="StoredValueDecodeException"/>, whose message is a constant.
/// </summary>
internal sealed class RelationalEnumIntegerCodec : IDataMappingCodec
{
    private readonly Type _enumType;
    private readonly Type _underlying;
    private readonly bool _flags;
    private readonly ulong _definedBits;
    private readonly object? _fallback;

    public RelationalEnumIntegerCodec(Type logicalType)
        : this(logicalType, fallback: null)
    {
    }

    /// <summary>An <c>enum-integer</c> codec that decodes an unrecognized value as <paramref name="fallback"/> (a member of the enum).</summary>
    public RelationalEnumIntegerCodec(Type logicalType, object? fallback)
    {
        ArgumentNullException.ThrowIfNull(logicalType);
        LogicalType = logicalType;
        _enumType = Nullable.GetUnderlyingType(logicalType) ?? logicalType;
        if (!_enumType.IsEnum) throw new ArgumentException("The enum-integer codec needs an enum type.", nameof(logicalType));
        _underlying = Enum.GetUnderlyingType(_enumType);
        _flags = _enumType.IsDefined(typeof(FlagsAttribute), inherit: false);
        _definedBits = _flags ? DefinedBits(_enumType) : 0UL;
        _fallback = fallback;
    }

    public string Id => RelationalColumnCodecIds.EnumInteger;
    public Type LogicalType { get; }
    public Type PhysicalType => typeof(long);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) =>
        logical is null ? null : Convert.ToInt64(logical, CultureInfo.InvariantCulture);

    public object? Decode(object? physical)
    {
        if (physical is null or DBNull) return RelationalColumnCodecNulls.DecodeNull(LogicalType);
        if (_enumType.IsInstanceOfType(physical)) return physical;
        object raw;
        try { raw = Convert.ChangeType(physical, _underlying, CultureInfo.InvariantCulture); }
        catch (Exception error) when (error is OverflowException or FormatException or InvalidCastException)
        {
            // No inner exception: .NET's FormatException quotes its input.
            return Unrecognized(physical);
        }
        if (!_flags && !Enum.IsDefined(_enumType, raw)) return Unrecognized(physical);
        if (_flags && (Bits(raw) & ~_definedBits) != 0) return Unrecognized(physical);
        return Enum.ToObject(_enumType, raw);
    }

    private object Unrecognized(object physical) => _fallback ?? throw new StoredValueDecodeException(physical);

    // Enum.GetValuesAsUnderlyingType is the AOT-safe enumeration; Enum.GetValues(Type) requires dynamic code.
    private static ulong DefinedBits(Type enumType)
    {
        var bits = 0UL;
        foreach (var value in Enum.GetValuesAsUnderlyingType(enumType)) bits |= Bits(value);
        return bits;
    }

    private static ulong Bits(object value) => Type.GetTypeCode(value.GetType()) switch
    {
        TypeCode.SByte or TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64 =>
            unchecked((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture)),
        _ => Convert.ToUInt64(value, CultureInfo.InvariantCulture)
    };
}

/// <summary><c>guid-text</c>: lower-case "D" text on write; <see cref="Guid.Parse(string)"/> on read.</summary>
internal sealed class RelationalGuidTextCodec(Type logicalType) : IDataMappingCodec
{
    private const string GuidFormat = "D";
    private const string NotGuid = "The column value is not a Guid in text form.";

    public string Id => RelationalColumnCodecIds.GuidText;
    public Type LogicalType { get; } = logicalType;
    public Type PhysicalType => typeof(string);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) => logical switch
    {
        null => null,
        Guid value => value.ToString(GuidFormat, CultureInfo.InvariantCulture),
        _ => throw new InvalidCastException(NotGuid)
    };

    public object? Decode(object? physical) => physical switch
    {
        null or DBNull => RelationalColumnCodecNulls.DecodeNull(LogicalType),
        Guid value => value,
        string text when Guid.TryParse(text, out var parsed) => parsed,
        _ => throw new InvalidCastException(NotGuid)
    };
}

/// <summary><c>datetime-utc</c>: a DateTime written as UTC to a timestamp-with-zone column whose driver binds only UTC.</summary>
internal sealed class RelationalDateTimeUtcCodec(Type logicalType) : IDataMappingCodec
{
    private const string NotTimestamp = "The column value is not a timestamp.";

    public string Id => RelationalColumnCodecIds.DateTimeUtc;
    public Type LogicalType { get; } = logicalType;
    public Type PhysicalType => typeof(DateTime);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) => logical switch
    {
        null => null,
        DateTime { Kind: DateTimeKind.Utc } value => value,
        DateTime { Kind: DateTimeKind.Local } value => value.ToUniversalTime(),
        DateTime value => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        _ => throw new InvalidCastException(NotTimestamp)
    };

    public object? Decode(object? physical) => physical switch
    {
        null or DBNull => RelationalColumnCodecNulls.DecodeNull(LogicalType),
        DateTime value => value,
        DateTimeOffset value => value.UtcDateTime,
        _ => throw new InvalidCastException(NotTimestamp)
    };
}

/// <summary><c>dto-utc</c>: a DateTimeOffset written at offset zero; a driver DateTime is accepted only as UTC (ruling Q3).</summary>
internal sealed class RelationalDateTimeOffsetUtcCodec(Type logicalType) : IDataMappingCodec
{
    private const string NotInstant = "The column value is not an instant with a known offset.";

    public string Id => RelationalColumnCodecIds.DateTimeOffsetUtc;
    public Type LogicalType { get; } = logicalType;
    public Type PhysicalType => typeof(DateTimeOffset);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) => logical switch
    {
        null => null,
        DateTimeOffset value => value.ToUniversalTime(),
        _ => throw new InvalidCastException(NotInstant)
    };

    public object? Decode(object? physical) => physical switch
    {
        null or DBNull => RelationalColumnCodecNulls.DecodeNull(LogicalType),
        DateTimeOffset value => value,
        DateTime { Kind: DateTimeKind.Utc } value => new DateTimeOffset(value, TimeSpan.Zero),
        _ => throw new InvalidCastException(NotInstant)
    };
}

/// <summary><c>dateonly-datetime</c>: a DateOnly written as midnight; a date or timestamp read back as its date.</summary>
internal sealed class RelationalDateOnlyCodec(Type logicalType) : IDataMappingCodec
{
    private const string NotDate = "The column value is not a date.";

    public string Id => RelationalColumnCodecIds.DateOnlyDateTime;
    public Type LogicalType { get; } = logicalType;
    public Type PhysicalType => typeof(DateTime);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) => logical switch
    {
        null => null,
        DateOnly value => value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
        _ => throw new InvalidCastException(NotDate)
    };

    public object? Decode(object? physical) => physical switch
    {
        null or DBNull => RelationalColumnCodecNulls.DecodeNull(LogicalType),
        DateOnly value => value,
        DateTime value => DateOnly.FromDateTime(value),
        DateTimeOffset value => DateOnly.FromDateTime(value.DateTime),
        _ => throw new InvalidCastException(NotDate)
    };
}

/// <summary><c>timeonly-timespan</c>: a TimeOnly written as its time of day; a time column read back as a TimeOnly.</summary>
internal sealed class RelationalTimeOnlyCodec(Type logicalType) : IDataMappingCodec
{
    private const string NotTime = "The column value is not a time of day.";

    public string Id => RelationalColumnCodecIds.TimeOnlyTimeSpan;
    public Type LogicalType { get; } = logicalType;
    public Type PhysicalType => typeof(TimeSpan);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) => logical switch
    {
        null => null,
        TimeOnly value => value.ToTimeSpan(),
        _ => throw new InvalidCastException(NotTime)
    };

    public object? Decode(object? physical)
    {
        switch (physical)
        {
            case null or DBNull:
                return RelationalColumnCodecNulls.DecodeNull(LogicalType);
            case TimeOnly value:
                return value;
            case TimeSpan span when span >= TimeSpan.Zero && span < TimeSpan.FromDays(1):
                return TimeOnly.FromTimeSpan(span);
            case DateTime moment:
                return TimeOnly.FromDateTime(moment);
            default:
                throw new InvalidCastException(NotTime);
        }
    }
}

/// <summary>
/// <c>json-text</c>: a complex or collection value held as JSON text the store cannot query, written in Koan's own
/// JSON encoding (DATA-0100 converters) and read back from text.
/// </summary>
internal sealed class RelationalJsonTextCodec : IDataMappingCodec
{
    private const string NotJson = "The column value is not JSON text for this property.";
    private static readonly JsonSerializerOptions Options = CreateOptions();
    private readonly Type _valueType;

    public RelationalJsonTextCodec(Type logicalType)
    {
        ArgumentNullException.ThrowIfNull(logicalType);
        LogicalType = logicalType;
        _valueType = Nullable.GetUnderlyingType(logicalType) ?? logicalType;
    }

    public string Id => RelationalColumnCodecIds.JsonText;
    public Type LogicalType { get; }
    public Type PhysicalType => typeof(string);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) =>
        logical is null ? null : JsonSerializer.Serialize(logical, _valueType, Options);

    public object? Decode(object? physical)
    {
        if (physical is null or DBNull) return RelationalColumnCodecNulls.DecodeNull(LogicalType);
        if (physical is not string text) throw new InvalidCastException(NotJson);
        try
        {
            return JsonSerializer.Deserialize(text, _valueType, Options);
        }
        catch (JsonException)
        {
            // No inner exception: a JsonException can quote the text it could not read.
            throw new InvalidCastException(NotJson);
        }
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = RelationalStructuredValueCodec.ApplyRealConverters(ComparableScalarEncoding.ApplyConverters(new JsonSerializerOptions
        {
            PropertyNamingPolicy = null,
            DictionaryKeyPolicy = null,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            PreferredObjectCreationHandling = JsonObjectCreationHandling.Replace,
        }));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
