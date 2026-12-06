using System.Globalization;
using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core.Model;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Relational.Mapping;

/// <summary>
/// The declared-encoding codec ids of the Columns layout (DATA-0183, 03a section 8). Each codec is constructed with the
/// exact property type, so its <see cref="IDataMappingCodec.LogicalType"/> equals the binding's logical type.
///
/// <para>No message here carries the physical value, and no decode failure keeps an inner exception: every stored codec
/// throws <see cref="StoredValueDecodeException"/>, whose message is a constant (04 section 2).</para>
/// </summary>
internal static class RelationalStoredCodecIds
{
    /// <summary>A bool as one of two declared tokens in a text (or untyped) column.</summary>
    internal const string BoolText = "koan.relational.columns.stored-bool-text.v1";

    /// <summary>A bool as one of two declared integral tokens in an integer column.</summary>
    internal const string BoolInteger = "koan.relational.columns.stored-bool-integer.v1";

    /// <summary>A temporal value as invariant-culture text in a declared format.</summary>
    internal const string Format = "koan.relational.columns.stored-format.v1";

    /// <summary>A DateTime or DateOnly as the digits of a digits-only format in an integer column.</summary>
    internal const string FormatInteger = "koan.relational.columns.stored-format-integer.v1";

    /// <summary>A DateTime (UTC) or DateTimeOffset as whole seconds or milliseconds since the Unix epoch.</summary>
    internal const string Epoch = "koan.relational.columns.stored-epoch.v1";

    /// <summary>An enum as its underlying number written as text.</summary>
    internal const string EnumNumberText = "koan.relational.columns.stored-enum-number-text.v1";

    /// <summary>An enum as the code each member declares with <c>[StoredValue]</c>.</summary>
    internal const string EnumCode = "koan.relational.columns.stored-enum-code.v1";

    /// <summary>An enum as its Koan name, when a fallback or a wrapper needs a codec over the automatic name form.</summary>
    internal const string EnumName = "koan.relational.columns.stored-enum-name.v1";

    /// <summary>A DateTimeOffset as the wall time of a declared zone in a column without an offset.</summary>
    internal const string Zone = "koan.relational.columns.stored-zone.v1";

    /// <summary>A wrapper: a declared token means null.</summary>
    internal const string Null = "koan.relational.columns.stored-null.v1";

    /// <summary>A wrapper: the trailing pad of fixed-width text is not part of the value.</summary>
    internal const string Trim = "koan.relational.columns.stored-trim.v1";

    /// <summary>The driver value untouched, as the base a wrapper decorates when the automatic row has no codec.</summary>
    internal const string Pass = "koan.relational.columns.stored-pass.v1";
}

/// <summary>Shared mechanics of the stored codecs: token text, temporal parsing and the encode refusal text.</summary>
internal static class RelationalStoredValues
{
    /// <summary>The encode refusal: the logical value is not of the codec's type. It names no value.</summary>
    internal const string NotOfLogicalType = "The value is not of the type the declared encoding writes.";

    /// <summary>The encode refusal of a code encoding: the member declares no <c>[StoredValue]</c>.</summary>
    internal const string NoStoredCode = "The enum member declares no stored code ([StoredValue]).";

    /// <summary>The invariant text of a physical value, for token comparison; <see langword="null"/> when it has none.</summary>
    internal static string? Text(object physical) => physical switch
    {
        string text => text,
        char single => single.ToString(),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => null
    };

    /// <summary>Formats a temporal value with an invariant-culture format.</summary>
    internal static string FormatTemporal(object logical, string format) => logical switch
    {
        DateTime value => value.ToString(format, CultureInfo.InvariantCulture),
        DateOnly value => value.ToString(format, CultureInfo.InvariantCulture),
        TimeOnly value => value.ToString(format, CultureInfo.InvariantCulture),
        DateTimeOffset value => value.ToString(format, CultureInfo.InvariantCulture),
        _ => throw new InvalidCastException(NotOfLogicalType)
    };

    /// <summary>Parses <paramref name="text"/> exactly with <paramref name="format"/> into <paramref name="temporal"/>.</summary>
    internal static bool TryParseTemporal(Type temporal, string text, string format, out object? value)
    {
        value = null;
        if (temporal == typeof(DateTime))
        {
            if (!DateTime.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
            value = parsed;
            return true;
        }
        if (temporal == typeof(DateOnly))
        {
            if (!DateOnly.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
            value = parsed;
            return true;
        }
        if (temporal == typeof(TimeOnly))
        {
            if (!TimeOnly.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
            value = parsed;
            return true;
        }
        if (temporal == typeof(DateTimeOffset))
        {
            if (!DateTimeOffset.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
            value = parsed;
            return true;
        }
        return false;
    }

    /// <summary>A physical integral value as <see cref="long"/>, or <see langword="null"/> when it is not one.</summary>
    internal static long? Integral(object physical)
    {
        try { return Convert.ToInt64(physical, CultureInfo.InvariantCulture); }
        catch (Exception error) when (error is OverflowException or FormatException or InvalidCastException)
        {
            // No inner exception and no message: .NET's FormatException quotes its input.
            return null;
        }
    }
}

/// <summary><c>stored-bool-text</c>: true and false as two declared tokens; an unrecognized token decodes as the fallback.</summary>
internal sealed class RelationalStoredBoolTextCodec(Type logicalType, string trueToken, string falseToken, bool? fallback)
    : IDataMappingCodec
{
    public string Id => RelationalStoredCodecIds.BoolText;
    public Type LogicalType { get; } = logicalType;
    public Type PhysicalType => typeof(string);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) => logical switch
    {
        null => null,
        bool value => value ? trueToken : falseToken,
        _ => throw new InvalidCastException(RelationalStoredValues.NotOfLogicalType)
    };

    public object? Decode(object? physical)
    {
        if (physical is null or DBNull) return RelationalColumnCodecNulls.DecodeNull(LogicalType);
        if (physical is bool flag) return flag;
        var text = RelationalStoredValues.Text(physical);
        if (string.Equals(text, trueToken, StringComparison.Ordinal)) return true;
        if (string.Equals(text, falseToken, StringComparison.Ordinal)) return false;
        return fallback ?? throw new StoredValueDecodeException(physical);
    }
}

/// <summary><c>stored-bool-integer</c>: true and false as two declared integral tokens in an integer column.</summary>
internal sealed class RelationalStoredBoolIntegerCodec(Type logicalType, long trueValue, long falseValue, bool? fallback)
    : IDataMappingCodec
{
    public string Id => RelationalStoredCodecIds.BoolInteger;
    public Type LogicalType { get; } = logicalType;
    public Type PhysicalType => typeof(long);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) => logical switch
    {
        null => null,
        bool value => value ? trueValue : falseValue,
        _ => throw new InvalidCastException(RelationalStoredValues.NotOfLogicalType)
    };

    public object? Decode(object? physical)
    {
        if (physical is null or DBNull) return RelationalColumnCodecNulls.DecodeNull(LogicalType);
        var number = RelationalStoredValues.Integral(physical);
        if (number == trueValue) return true;
        if (number == falseValue) return false;
        return fallback ?? throw new StoredValueDecodeException(physical);
    }
}

/// <summary><c>stored-format</c>: a DateTime, DateOnly, TimeOnly or DateTimeOffset as invariant-culture text in a declared format.</summary>
internal sealed class RelationalStoredFormatCodec : IDataMappingCodec
{
    private readonly Type _temporal;
    private readonly string _format;

    public RelationalStoredFormatCodec(Type logicalType, string format)
    {
        ArgumentNullException.ThrowIfNull(logicalType);
        ArgumentNullException.ThrowIfNull(format);
        LogicalType = logicalType;
        _temporal = Nullable.GetUnderlyingType(logicalType) ?? logicalType;
        _format = format;
    }

    public string Id => RelationalStoredCodecIds.Format;
    public Type LogicalType { get; }
    public Type PhysicalType => typeof(string);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) =>
        logical is null ? null : RelationalStoredValues.FormatTemporal(logical, _format);

    public object? Decode(object? physical)
    {
        if (physical is null or DBNull) return RelationalColumnCodecNulls.DecodeNull(LogicalType);
        if (_temporal.IsInstanceOfType(physical)) return physical;
        var text = RelationalStoredValues.Text(physical);
        return text is not null && RelationalStoredValues.TryParseTemporal(_temporal, text, _format, out var value)
            ? value
            : throw new StoredValueDecodeException(physical);
    }
}

/// <summary><c>stored-format-integer</c>: a DateTime or DateOnly as the digits of a fixed-width, digits-only format.</summary>
internal sealed class RelationalStoredFormatIntegerCodec : IDataMappingCodec
{
    private readonly Type _temporal;
    private readonly string _format;

    public RelationalStoredFormatIntegerCodec(Type logicalType, string format)
    {
        ArgumentNullException.ThrowIfNull(logicalType);
        ArgumentNullException.ThrowIfNull(format);
        LogicalType = logicalType;
        _temporal = Nullable.GetUnderlyingType(logicalType) ?? logicalType;
        _format = format;
    }

    public string Id => RelationalStoredCodecIds.FormatInteger;
    public Type LogicalType { get; }
    public Type PhysicalType => typeof(long);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) =>
        logical is null
            ? null
            : long.Parse(RelationalStoredValues.FormatTemporal(logical, _format), NumberStyles.None, CultureInfo.InvariantCulture);

    public object? Decode(object? physical)
    {
        if (physical is null or DBNull) return RelationalColumnCodecNulls.DecodeNull(LogicalType);
        if (_temporal.IsInstanceOfType(physical)) return physical;
        if (RelationalStoredValues.Integral(physical) is not { } number || number < 0)
            throw new StoredValueDecodeException(physical);
        // A leading zero is not stored in an integer: the format is fixed-width, so pad back to its width.
        var digits = number.ToString(CultureInfo.InvariantCulture).PadLeft(_format.Length, '0');
        return digits.Length == _format.Length &&
               RelationalStoredValues.TryParseTemporal(_temporal, digits, _format, out var value)
            ? value
            : throw new StoredValueDecodeException(physical);
    }
}

/// <summary><c>stored-epoch</c>: a DateTime (as UTC) or a DateTimeOffset as whole seconds or milliseconds since 1970-01-01Z.</summary>
internal sealed class RelationalStoredEpochCodec : IDataMappingCodec
{
    private readonly Type _temporal;
    private readonly StoredEpoch _unit;

    public RelationalStoredEpochCodec(Type logicalType, StoredEpoch unit)
    {
        ArgumentNullException.ThrowIfNull(logicalType);
        LogicalType = logicalType;
        _temporal = Nullable.GetUnderlyingType(logicalType) ?? logicalType;
        _unit = unit;
    }

    public string Id => RelationalStoredCodecIds.Epoch;
    public Type LogicalType { get; }
    public Type PhysicalType => typeof(long);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical)
    {
        var instant = logical switch
        {
            null => (DateTimeOffset?)null,
            DateTime { Kind: DateTimeKind.Utc } value => new DateTimeOffset(value),
            DateTime { Kind: DateTimeKind.Local } value => new DateTimeOffset(value.ToUniversalTime()),
            DateTime value => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)),
            DateTimeOffset value => value,
            _ => throw new InvalidCastException(RelationalStoredValues.NotOfLogicalType)
        };
        if (instant is not { } moment) return null;
        return _unit == StoredEpoch.Milliseconds ? moment.ToUnixTimeMilliseconds() : moment.ToUnixTimeSeconds();
    }

    public object? Decode(object? physical)
    {
        if (physical is null or DBNull) return RelationalColumnCodecNulls.DecodeNull(LogicalType);
        if (_temporal.IsInstanceOfType(physical)) return physical;
        if (RelationalStoredValues.Integral(physical) is not { } number) throw new StoredValueDecodeException(physical);
        DateTimeOffset moment;
        try
        {
            moment = _unit == StoredEpoch.Milliseconds
                ? DateTimeOffset.FromUnixTimeMilliseconds(number)
                : DateTimeOffset.FromUnixTimeSeconds(number);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new StoredValueDecodeException(physical);
        }
        // Each branch boxes on its own: a DateTime/DateTimeOffset conditional would convert the DateTime back.
        return _temporal == typeof(DateTime) ? (object)moment.UtcDateTime : moment;
    }
}

/// <summary><c>stored-enum-number-text</c>: an enum as its underlying number written as text; decodes through <c>enum-integer</c>.</summary>
internal sealed class RelationalStoredEnumNumberTextCodec : IDataMappingCodec
{
    private readonly Type _enumType;
    private readonly RelationalEnumIntegerCodec _number;
    private readonly object? _fallback;

    public RelationalStoredEnumNumberTextCodec(Type logicalType, object? fallback)
    {
        ArgumentNullException.ThrowIfNull(logicalType);
        LogicalType = logicalType;
        _enumType = Nullable.GetUnderlyingType(logicalType) ?? logicalType;
        _number = new RelationalEnumIntegerCodec(logicalType);
        _fallback = fallback;
    }

    public string Id => RelationalStoredCodecIds.EnumNumberText;
    public Type LogicalType { get; }
    public Type PhysicalType => typeof(string);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) => logical switch
    {
        null => null,
        Enum value => Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
        _ => throw new InvalidCastException(RelationalStoredValues.NotOfLogicalType)
    };

    public object? Decode(object? physical)
    {
        if (physical is null or DBNull) return RelationalColumnCodecNulls.DecodeNull(LogicalType);
        if (_enumType.IsInstanceOfType(physical)) return physical;
        object? number = physical;
        if (physical is string text)
            number = long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : (object?)null;
        if (number is null) return Unrecognized(physical);
        try { return _number.Decode(number); }
        catch (StoredValueDecodeException) { return Unrecognized(physical); }
    }

    private object Unrecognized(object physical) => _fallback ?? throw new StoredValueDecodeException(physical);
}

/// <summary><c>stored-enum-code</c>: an enum as the code each member declares with <c>[StoredValue]</c>, as text or as an integer.</summary>
internal sealed class RelationalStoredEnumCodeCodec : IDataMappingCodec
{
    private readonly Type _enumType;
    private readonly bool _integer;
    private readonly object? _fallback;
    private readonly Dictionary<object, object> _physicalByMember = new();
    private readonly Dictionary<string, object> _memberByCode = new(StringComparer.Ordinal);

    public RelationalStoredEnumCodeCodec(Type logicalType, IReadOnlyList<RelationalStoredCode> codes, bool integer, object? fallback)
    {
        ArgumentNullException.ThrowIfNull(logicalType);
        ArgumentNullException.ThrowIfNull(codes);
        LogicalType = logicalType;
        _enumType = Nullable.GetUnderlyingType(logicalType) ?? logicalType;
        _integer = integer;
        _fallback = fallback;
        foreach (var code in codes)
        {
            if (integer)
            {
                var number = long.Parse(code.Code, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                _physicalByMember.TryAdd(code.Member, number);
                _memberByCode[number.ToString(CultureInfo.InvariantCulture)] = code.Member;
            }
            else
            {
                _physicalByMember.TryAdd(code.Member, code.Code);
                _memberByCode[code.Code] = code.Member;
            }
        }
    }

    public string Id => RelationalStoredCodecIds.EnumCode;
    public Type LogicalType { get; }
    public Type PhysicalType => _integer ? typeof(long) : typeof(string);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical)
    {
        if (logical is null) return null;
        if (!_enumType.IsInstanceOfType(logical)) throw new InvalidCastException(RelationalStoredValues.NotOfLogicalType);
        return _physicalByMember.TryGetValue(logical, out var physical)
            ? physical
            : throw new InvalidCastException(RelationalStoredValues.NoStoredCode);
    }

    public object? Decode(object? physical)
    {
        if (physical is null or DBNull) return RelationalColumnCodecNulls.DecodeNull(LogicalType);
        if (_enumType.IsInstanceOfType(physical)) return physical;
        var code = _integer
            ? RelationalStoredValues.Integral(physical)?.ToString(CultureInfo.InvariantCulture)
            : RelationalStoredValues.Text(physical);
        if (code is not null && _memberByCode.TryGetValue(code, out var member)) return member;
        return _fallback ?? throw new StoredValueDecodeException(physical);
    }
}

/// <summary>
/// <c>stored-enum-name</c>: an enum as its Koan name (<see cref="EnumStorageEncoding"/>), used when a fallback or a
/// wrapper needs a codec over the automatic name form. A codec disables the declared-order Rank CASE, so such a binding
/// keeps equality only.
/// </summary>
internal sealed class RelationalStoredEnumNameCodec : IDataMappingCodec
{
    private readonly Type _enumType;
    private readonly object? _fallback;

    public RelationalStoredEnumNameCodec(Type logicalType, object? fallback)
    {
        ArgumentNullException.ThrowIfNull(logicalType);
        LogicalType = logicalType;
        _enumType = Nullable.GetUnderlyingType(logicalType) ?? logicalType;
        _fallback = fallback;
    }

    public string Id => RelationalStoredCodecIds.EnumName;
    public Type LogicalType { get; }
    public Type PhysicalType => typeof(string);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) => logical switch
    {
        null => null,
        Enum value => EnumStorageEncoding.Format(value),
        _ => throw new InvalidCastException(RelationalStoredValues.NotOfLogicalType)
    };

    public object? Decode(object? physical)
    {
        if (physical is null or DBNull) return RelationalColumnCodecNulls.DecodeNull(LogicalType);
        if (_enumType.IsInstanceOfType(physical)) return physical;
        if (physical is string text)
        {
            try { return EnumStorageEncoding.Parse(text, _enumType); }
            catch (Exception error) when (error is System.Text.Json.JsonException or ArgumentException)
            {
                // No inner exception: the parser's message quotes the stored text.
            }
        }
        return _fallback ?? throw new StoredValueDecodeException(physical);
    }
}

/// <summary>
/// <c>stored-zone</c>: a DateTimeOffset as the wall time of a declared zone in a column without an offset. Encode writes
/// the zone's wall time as an Unspecified DateTime; decode takes the zone's offset at that wall time (an ambiguous hour
/// takes the standard offset). An untyped column may hold text: only the offset-free forms below are read.
/// </summary>
internal sealed class RelationalStoredZoneCodec : IDataMappingCodec
{
    private static readonly string[] StoredZoneTextForms = ["yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm:ss.FFFFFFF"];
    private readonly TimeZoneInfo _zone;

    public RelationalStoredZoneCodec(Type logicalType, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(logicalType);
        ArgumentNullException.ThrowIfNull(zone);
        LogicalType = logicalType;
        _zone = zone;
    }

    public string Id => RelationalStoredCodecIds.Zone;
    public Type LogicalType { get; }
    public Type PhysicalType => typeof(DateTime);
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) => logical switch
    {
        null => null,
        DateTimeOffset value => DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(value, _zone).DateTime, DateTimeKind.Unspecified),
        _ => throw new InvalidCastException(RelationalStoredValues.NotOfLogicalType)
    };

    public object? Decode(object? physical)
    {
        switch (physical)
        {
            case null or DBNull:
                return RelationalColumnCodecNulls.DecodeNull(LogicalType);
            case DateTimeOffset value:
                return value;
            case DateTime wall:
                return InZone(wall);
            case string text when DateTime.TryParseExact(
                text, StoredZoneTextForms, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed):
                return InZone(parsed);
            default:
                throw new StoredValueDecodeException(physical);
        }
    }

    private DateTimeOffset InZone(DateTime wall)
    {
        var unspecified = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
        return new DateTimeOffset(unspecified, _zone.GetUtcOffset(unspecified));
    }
}

/// <summary><c>stored-null</c>: wraps a base codec; the declared token means null on read and is written for null.</summary>
internal sealed class RelationalStoredNullCodec : IDataMappingCodec
{
    private readonly IDataMappingCodec _inner;
    private readonly string _token;
    private readonly object _physicalToken;
    private readonly bool _trim;

    public RelationalStoredNullCodec(IDataMappingCodec inner, string token, bool trim)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(token);
        _inner = inner;
        _token = token;
        _trim = trim;
        _physicalToken = PhysicalToken(token, Nullable.GetUnderlyingType(inner.PhysicalType) ?? inner.PhysicalType);
    }

    // The token as a value of the inner codec's physical type, so null writes a value the column's type accepts. A token
    // that does not fit throws FormatException, InvalidCastException or OverflowException (the binder refuses it, B25);
    // those messages carry the declared token, never a stored value.
    private static object PhysicalToken(string token, Type physical)
    {
        if (physical == typeof(string)) return token;
        if (physical == typeof(Guid)) return Guid.Parse(token);
        if (physical == typeof(DateTime)) return DateTime.Parse(token, CultureInfo.InvariantCulture, DateTimeStyles.None);
        if (physical == typeof(DateTimeOffset)) return DateTimeOffset.Parse(token, CultureInfo.InvariantCulture, DateTimeStyles.None);
        if (physical == typeof(DateOnly)) return DateOnly.Parse(token, CultureInfo.InvariantCulture, DateTimeStyles.None);
        if (physical == typeof(TimeOnly)) return TimeOnly.Parse(token, CultureInfo.InvariantCulture, DateTimeStyles.None);
        if (physical == typeof(TimeSpan)) return TimeSpan.Parse(token, CultureInfo.InvariantCulture);
        if (physical.IsEnum) return token;
        if (typeof(IConvertible).IsAssignableFrom(physical))
            return Convert.ChangeType(token, physical, CultureInfo.InvariantCulture);
        throw new InvalidCastException(RelationalStoredValues.NotOfLogicalType);
    }

    public string Id => RelationalStoredCodecIds.Null;
    public Type LogicalType => _inner.LogicalType;
    public Type PhysicalType => _inner.PhysicalType;
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) => logical is null ? _physicalToken : _inner.Encode(logical);

    public object? Decode(object? physical)
    {
        if (physical is null or DBNull) return _inner.Decode(physical);
        if (_physicalToken is not string && TokensEqual(_physicalToken, physical)) return RelationalColumnCodecNulls.DecodeNull(LogicalType);
        var text = RelationalStoredValues.Text(physical);
        if (string.Equals(text, _token, StringComparison.Ordinal) ||
            (_trim && text is not null && string.Equals(text.TrimEnd(' '), _token, StringComparison.Ordinal)))
            return RelationalColumnCodecNulls.DecodeNull(LogicalType);
        return _inner.Decode(physical);
    }

    private static bool TokensEqual(object token, object physical)
    {
        if (token.Equals(physical)) return true;
        if (TryAsIntegral(token, out var left) && TryAsIntegral(physical, out var right))
            return left == right;
        return false;
    }

    private static bool TryAsIntegral(object value, out decimal integral)
    {
        switch (value)
        {
            case sbyte v: integral = v; return true;
            case byte v: integral = v; return true;
            case short v: integral = v; return true;
            case ushort v: integral = v; return true;
            case int v: integral = v; return true;
            case uint v: integral = v; return true;
            case long v: integral = v; return true;
            case ulong v: integral = v; return true;
            default: integral = default; return false;
        }
    }
}

/// <summary>
/// <c>stored-trim</c>: wraps a base codec; the trailing pad of fixed-width text is removed before decoding. A string
/// comparand (a StartsWith pattern over an enum) is passed through untouched.
/// </summary>
internal sealed class RelationalStoredTrimCodec : IDataMappingCodec
{
    private readonly IDataMappingCodec _inner;
    private readonly bool _textValue;

    public RelationalStoredTrimCodec(IDataMappingCodec inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        _textValue = (Nullable.GetUnderlyingType(inner.LogicalType) ?? inner.LogicalType) == typeof(string);
    }

    public string Id => RelationalStoredCodecIds.Trim;
    public Type LogicalType => _inner.LogicalType;
    public Type PhysicalType => _inner.PhysicalType;
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) =>
        logical is string pattern && !_textValue ? pattern : _inner.Encode(logical);

    public object? Decode(object? physical) =>
        _inner.Decode(physical is string text ? text.TrimEnd(' ') : physical);
}

/// <summary><c>stored-pass</c>: the driver value untouched, as the base of a wrapper when the automatic row has no codec.</summary>
internal sealed class RelationalStoredPassCodec : IDataMappingCodec
{
    private readonly Type _valueType;

    public RelationalStoredPassCodec(Type logicalType)
    {
        ArgumentNullException.ThrowIfNull(logicalType);
        LogicalType = logicalType;
        _valueType = Nullable.GetUnderlyingType(logicalType) ?? logicalType;
    }

    public string Id => RelationalStoredCodecIds.Pass;
    public Type LogicalType { get; }
    public Type PhysicalType => _valueType;
    public bool CanEncode => true;
    public bool CanDecode => true;

    public object? Encode(object? logical) => logical;

    public object? Decode(object? physical)
    {
        if (physical is null or DBNull) return RelationalColumnCodecNulls.DecodeNull(LogicalType);
        if (_valueType.IsInstanceOfType(physical)) return physical;
        if (_valueType == typeof(Guid) && physical is string guid && Guid.TryParse(guid, out var parsed)) return parsed;
        if (physical is IConvertible && typeof(IConvertible).IsAssignableFrom(_valueType))
        {
            try { return Convert.ChangeType(physical, _valueType, CultureInfo.InvariantCulture); }
            catch (Exception error) when (error is OverflowException or FormatException or InvalidCastException)
            {
                // No inner exception: .NET's FormatException quotes its input.
            }
        }
        throw new StoredValueDecodeException(physical);
    }
}

/// <summary>One enum member's declared <c>[StoredValue]</c> code.</summary>
internal sealed record RelationalStoredCode(string Name, object Member, string Code);

/// <summary>What a property declares: its <c>[Stored]</c> attribute (if any) and, for an enum, its members' codes.</summary>
internal sealed record RelationalStoredDeclaration(
    PropertyInfo Property,
    StoredAttribute? Attribute,
    IReadOnlyList<RelationalStoredCode> Codes);

/// <summary>The values a declared-encoding refusal text names (04 section 5, B25-B29).</summary>
internal sealed record RelationalStoredRefusal
{
    /// <summary>B25: the <c>[Stored]</c> members that conflict or do not apply.</summary>
    public string? Members { get; init; }

    /// <summary>B26: the declared encoding as written, for example <c>Epoch = Seconds</c>.</summary>
    public string? Encoding { get; init; }

    /// <summary>B27: the declared fallback.</summary>
    public string? Fallback { get; init; }

    /// <summary>B27: the declared tokens the fallback may name.</summary>
    public string? Tokens { get; init; }

    /// <summary>B28: the declared zone id.</summary>
    public string? Zone { get; init; }

    /// <summary>B29: the declared codec type.</summary>
    public string? CodecType { get; init; }
}

/// <summary>
/// Declared encodings (DATA-0183, 03a section 8): reads <c>[Stored]</c> and enum members' <c>[StoredValue]</c>, checks
/// the combination rules, and chooses a declared codec and the comparisons it keeps for one column family. A
/// declaration replaces the automatic row of 03a section 7; <c>Null</c>, <c>Trim</c> and an enum <c>Fallback</c> alone
/// decorate it.
/// </summary>
internal static class RelationalStoredEncodings
{
    private const string OrderTemplate = "yyyyMMddHHmmssfffffff";
    private const string OrderSeparators = "-/:.T ";
    private const int OrderFractionStart = 15;
    private const string MemberTrue = nameof(StoredAttribute.True);
    private const string MemberFalse = nameof(StoredAttribute.False);
    private const string MemberFormat = nameof(StoredAttribute.Format);
    private const string MemberEpoch = nameof(StoredAttribute.Epoch);
    private const string MemberEnumForm = nameof(StoredAttribute.EnumForm);
    private const string MemberNull = nameof(StoredAttribute.Null);
    private const string MemberTrim = nameof(StoredAttribute.Trim);
    private const string MemberZone = nameof(StoredAttribute.Zone);
    private const string MemberFallback = nameof(StoredAttribute.Fallback);
    private const string MemberCodec = nameof(StoredAttribute.Codec);
    private const string MemberCodecPreservesOrder = nameof(StoredAttribute.CodecPreservesOrder);
    private const string MemberStoredValue = "StoredValue";
    private const string ListSeparator = ", ";

    /// <summary>The declaration of <paramref name="property"/>, read from <see cref="EntityDescriptor"/> (R52).</summary>
    internal static RelationalStoredDeclaration? Read(PropertyInfo property)
    {
        ArgumentNullException.ThrowIfNull(property);
        var entityType = property.ReflectedType ?? property.DeclaringType;
        return entityType is null ? null : Read(entityType, property);
    }

    /// <summary>The declaration of <paramref name="property"/> on <paramref name="entityType"/>, read from <see cref="EntityDescriptor"/> (R52).</summary>
    internal static RelationalStoredDeclaration? Read(Type entityType, PropertyInfo property)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(property);
        if (!EntityDescriptor.TryFor(entityType, out var descriptor)) return null;
        if (descriptor.Member(property.Name)?.Stored is not { } stored) return null;
        var codes = stored.Codes.Count == 0
            ? Array.Empty<RelationalStoredCode>()
            : stored.Codes.Select(static code => new RelationalStoredCode(code.Name, code.Member, code.Code)).ToArray();
        return stored.Attribute is null && codes.Length == 0
            ? null
            : new RelationalStoredDeclaration(property, stored.Attribute, codes);
    }

    /// <summary>
    /// The declared value choice for <paramref name="declaration"/> on a column of <paramref name="state"/>'s family.
    /// <paramref name="automatic"/> is the automatic row, consulted only when the declaration decorates it.
    /// </summary>
    internal static RelationalValueChoice Choose(
        RelationalStoredDeclaration declaration,
        RelationalColumnState? state,
        Func<RelationalValueChoice> automatic)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(automatic);
        var property = declaration.Property;
        var stored = declaration.Attribute;
        var type = property.PropertyType;
        var e = Nullable.GetUnderlyingType(type) ?? type;
        var f = state?.Family ?? RelationalColumnFamily.Unknown;

        if (Invalid(declaration, type, e) is { } members)
            return Refuse(SchemaInvestigationCodes.StoredDeclarationInvalid, new RelationalStoredRefusal { Members = members });

        if (stored?.Codec is not null) return Custom(stored, type, f);

        RelationalValueChoice basis;
        if (stored is { True: { } trueToken, False: { } falseToken }) basis = BoolPair(stored, trueToken, falseToken, type, f);
        else if (stored?.Format is { } format) basis = Format(format, type, e, f);
        else if (stored is { Epoch: not StoredEpoch.None }) basis = Epoch(stored.Epoch, type, f);
        else if (stored?.Zone is { } zone) basis = Zone(zone, type, f);
        else if (e.IsEnum) basis = Enumeration(declaration, type, e, f, automatic);
        else basis = automatic();

        return basis.IsRefused ? basis : Wrap(basis, stored, type, e, f);
    }

    /// <summary>
    /// Whether a format preserves order as text (and as digits): without the separators <c>- / : . T</c> and space, the
    /// rest is a prefix of <c>yyyyMMddHHmmssfffffff</c> that ends on a whole token. <c>yyyyMMdd</c> and
    /// <c>yyyy-MM-dd HH:mm</c> preserve order; <c>dd/MM/yyyy</c> does not.
    /// </summary>
    internal static bool PreservesOrder(string format)
    {
        ArgumentNullException.ThrowIfNull(format);
        var stripped = string.Concat(format.Where(static character => !OrderSeparators.Contains(character)));
        if (stripped.Length == 0 || !OrderTemplate.StartsWith(stripped, StringComparison.Ordinal)) return false;
        return stripped.Length >= OrderFractionStart || stripped.Length is 4 or 6 or 8 or 10 or 12 or 14;
    }

    /// <summary>Whether a format writes fixed-width digits only (y, M, d, H, m, s and f runs of a fixed width).</summary>
    internal static bool IsDigitsOnly(string format, out int digitWidth)
    {
        ArgumentNullException.ThrowIfNull(format);
        digitWidth = 0;
        if (format.Length == 0) return false;
        var index = 0;
        while (index < format.Length)
        {
            var token = format[index];
            var run = 1;
            while (index + run < format.Length && format[index + run] == token) run++;
            var fixedWidth = token switch
            {
                'y' => run is 2 or 4,
                'M' or 'd' or 'H' or 'm' or 's' => run == 2,
                'f' => run is >= 1 and <= 7,
                _ => false
            };
            if (!fixedWidth) return false;
            digitWidth += run;
            index += run;
        }
        return true;
    }

    // B25: the members that conflict or do not apply, or null when the declaration is coherent.
    private static string? Invalid(RelationalStoredDeclaration declaration, Type type, Type e)
    {
        var stored = declaration.Attribute;
        var anyCodes = declaration.Codes.Count != 0;
        var enumForm = stored is not null && stored.EnumForm != StoredEnumForm.Automatic;

        var forms = new List<string>();
        if (stored is not null)
        {
            if (stored.True is not null || stored.False is not null) forms.Add(BoolMembers(stored));
            if (stored.Format is not null) forms.Add(MemberFormat);
            if (stored.Epoch != StoredEpoch.None) forms.Add(MemberEpoch);
            if (stored.Zone is not null) forms.Add(MemberZone);
            if (stored.Codec is not null) forms.Add(MemberCodec);
        }
        if (enumForm || anyCodes)
            forms.Add(enumForm && anyCodes ? MemberEnumForm + ListSeparator + MemberStoredValue
                : enumForm ? MemberEnumForm : MemberStoredValue);
        if (forms.Count > 1) return string.Join(ListSeparator, forms);

        if (anyCodes && declaration.Codes.Select(static code => code.Code).Distinct(StringComparer.Ordinal).Count() != declaration.Codes.Count)
            return MemberStoredValue;
        if (stored is null) return null;

        if ((stored.True is null) != (stored.False is null)) return stored.True is null ? MemberFalse : MemberTrue;
        if (stored.True is not null &&
            (e != typeof(bool) || string.Equals(stored.True, stored.False, StringComparison.Ordinal)))
            return BoolMembers(stored);
        if (stored.Format is { } format &&
            (format.Length == 0 || !IsTemporal(e) || (e == typeof(DateTimeOffset) && !HasOffset(format))))
            return MemberFormat;
        if (!Enum.IsDefined(stored.Epoch) ||
            (stored.Epoch != StoredEpoch.None && e != typeof(DateTime) && e != typeof(DateTimeOffset)))
            return MemberEpoch;
        if (!Enum.IsDefined(stored.EnumForm) || (enumForm && !e.IsEnum)) return MemberEnumForm;
        if ((stored.EnumForm is StoredEnumForm.Name or StoredEnumForm.Number) && anyCodes)
            return MemberEnumForm + ListSeparator + MemberStoredValue;
        if (stored.EnumForm == StoredEnumForm.Code && !anyCodes) return MemberEnumForm;
        if (stored.Zone is not null && e != typeof(DateTimeOffset)) return MemberZone;
        if (stored.CodecPreservesOrder && stored.Codec is null) return MemberCodecPreservesOrder;
        if (stored.Codec is not null)
        {
            var decorations = new List<string> { MemberCodec };
            if (stored.Null is not null) decorations.Add(MemberNull);
            if (stored.Trim) decorations.Add(MemberTrim);
            if (stored.Fallback is not null) decorations.Add(MemberFallback);
            if (decorations.Count > 1) return string.Join(ListSeparator, decorations);
        }
        if (stored.Null is not null && !RelationalColumnsMapping.IsScalarValue(type)) return MemberNull;
        if (stored.Trim)
        {
            var trimmable = (e == typeof(string) && forms.Count == 0) ||
                            (e.IsEnum && stored.EnumForm != StoredEnumForm.Number);
            if (!trimmable) return forms.Count == 0 ? MemberTrim : forms[0] + ListSeparator + MemberTrim;
        }
        if (stored.Fallback is not null && stored.True is null && !e.IsEnum) return MemberFallback;
        return null;
    }

    // A custom codec (B29 when unusable): created once per bound plan through its public parameterless constructor.
    private static RelationalValueChoice Custom(StoredAttribute stored, Type type, RelationalColumnFamily f)
    {
        var codecType = stored.Codec!;
        var name = RelationalColumnNames.FriendlyName(codecType);
        IDataMappingCodec? codec = null;
        if (typeof(IDataMappingCodec).IsAssignableFrom(codecType) && !codecType.IsAbstract &&
            !codecType.ContainsGenericParameters && codecType.GetConstructor(Type.EmptyTypes) is { } constructor)
        {
            try { codec = constructor.Invoke(null) as IDataMappingCodec; }
            catch (Exception error) when (error is TargetInvocationException or MemberAccessException or
                                              NotSupportedException or TypeLoadException)
            {
                codec = null;
            }
        }
        if (codec is null || codec.LogicalType != type || !codec.CanEncode || !codec.CanDecode)
            return Refuse(SchemaInvestigationCodes.CodecTypeInvalid, new RelationalStoredRefusal { CodecType = name });

        var physical = Nullable.GetUnderlyingType(codec.PhysicalType) ?? codec.PhysicalType;
        var accepted = physical == typeof(string) ? f is RelationalColumnFamily.Text or RelationalColumnFamily.Json or RelationalColumnFamily.Unknown
            : IsIntegral(physical) ? f is RelationalColumnFamily.Integer or RelationalColumnFamily.Decimal
            : physical == typeof(float) || physical == typeof(double) ? f is RelationalColumnFamily.Real
            : physical == typeof(decimal) ? f is RelationalColumnFamily.Decimal
            : physical == typeof(bool) ? f is RelationalColumnFamily.Boolean
            : physical == typeof(byte[]) ? f is RelationalColumnFamily.Binary
            : physical == typeof(Guid) ? f is RelationalColumnFamily.Uuid
            : physical == typeof(DateTime) && f is RelationalColumnFamily.Timestamp;
        if (!accepted)
            return Refuse(SchemaInvestigationCodes.StoredEncodingFamily,
                new RelationalStoredRefusal { Encoding = $"{MemberCodec} = typeof({name})" });

        var ordered = stored.CodecPreservesOrder;
        return Coded(codec, equatable: true, rangeable: ordered, orderable: ordered, caveat: null);
    }

    private static RelationalValueChoice BoolPair(
        StoredAttribute stored, string trueToken, string falseToken, Type type, RelationalColumnFamily f)
    {
        bool? fallback = null;
        if (stored.Fallback is { } declared)
        {
            if (string.Equals(declared, trueToken, StringComparison.Ordinal)) fallback = true;
            else if (string.Equals(declared, falseToken, StringComparison.Ordinal)) fallback = false;
            else
                return Refuse(SchemaInvestigationCodes.StoredFallbackInvalid,
                    new RelationalStoredRefusal { Fallback = declared, Tokens = trueToken + ListSeparator + falseToken });
        }

        switch (f)
        {
            case RelationalColumnFamily.Text or RelationalColumnFamily.Unknown:
                return Equality(new RelationalStoredBoolTextCodec(type, trueToken, falseToken, fallback));
            case RelationalColumnFamily.Integer
                when long.TryParse(trueToken, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whenTrue) &&
                     long.TryParse(falseToken, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whenFalse) &&
                     whenTrue != whenFalse:
                return Equality(new RelationalStoredBoolIntegerCodec(type, whenTrue, whenFalse, fallback));
            default:
                return Refuse(SchemaInvestigationCodes.StoredEncodingFamily,
                    new RelationalStoredRefusal { Encoding = $"{MemberTrue} = \"{trueToken}\", {MemberFalse} = \"{falseToken}\"" });
        }
    }

    private static RelationalValueChoice Format(string format, Type type, Type e, RelationalColumnFamily f)
    {
        var ordered = PreservesOrder(format);
        if (f is RelationalColumnFamily.Text or RelationalColumnFamily.Unknown)
            return Coded(new RelationalStoredFormatCodec(type, format), true, ordered, ordered, null);
        if (f == RelationalColumnFamily.Integer &&
            (e == typeof(DateTime) || e == typeof(DateOnly)) &&
            IsDigitsOnly(format, out var digitWidth) &&
            digitWidth <= 18)
            return Coded(new RelationalStoredFormatIntegerCodec(type, format), true, ordered, ordered, null);
        return Refuse(SchemaInvestigationCodes.StoredEncodingFamily,
            new RelationalStoredRefusal { Encoding = $"{MemberFormat} = \"{format}\"" });
    }

    private static RelationalValueChoice Epoch(StoredEpoch unit, Type type, RelationalColumnFamily f) =>
        f is RelationalColumnFamily.Integer or RelationalColumnFamily.Decimal
            ? Coded(new RelationalStoredEpochCodec(type, unit), true, true, true, null)
            : Refuse(SchemaInvestigationCodes.StoredEncodingFamily,
                new RelationalStoredRefusal { Encoding = $"{MemberEpoch} = {unit}" });

    private static RelationalValueChoice Zone(string id, Type type, RelationalColumnFamily f)
    {
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
            return Refuse(SchemaInvestigationCodes.StoredZoneUnknown, new RelationalStoredRefusal { Zone = id });
        }

        // A zone with daylight saving repeats an hour, so its wall times do not order like the instants they mean.
        var daylight = zone.SupportsDaylightSavingTime;
        var caveat = daylight ? SchemaInvestigationCodes.Caveats.ZoneAmbiguousHour : null;
        return f switch
        {
            RelationalColumnFamily.Timestamp => Coded(new RelationalStoredZoneCodec(type, zone), true, !daylight, !daylight, caveat),
            // The stored form of an untyped column does not order reliably.
            RelationalColumnFamily.Unknown => Coded(new RelationalStoredZoneCodec(type, zone), true, false, false, caveat),
            _ => Refuse(SchemaInvestigationCodes.StoredEncodingFamily,
                new RelationalStoredRefusal { Encoding = $"{MemberZone} = \"{id}\"" })
        };
    }

    private static RelationalValueChoice Enumeration(
        RelationalStoredDeclaration declaration,
        Type type,
        Type e,
        RelationalColumnFamily f,
        Func<RelationalValueChoice> automatic)
    {
        var stored = declaration.Attribute;
        var codes = declaration.Codes;
        var form = codes.Count != 0 ? StoredEnumForm.Code : stored?.EnumForm ?? StoredEnumForm.Automatic;

        object? fallback = null;
        if (stored?.Fallback is { } declared)
        {
            fallback = codes.FirstOrDefault(code => string.Equals(code.Code, declared, StringComparison.Ordinal))?.Member;
            if (fallback is null && Enum.GetNames(e).Contains(declared, StringComparer.Ordinal))
                fallback = Enum.Parse(e, declared);
            if (fallback is null)
                return Refuse(SchemaInvestigationCodes.StoredFallbackInvalid, new RelationalStoredRefusal
                {
                    Fallback = declared,
                    Tokens = string.Join(ListSeparator,
                        codes.Select(static code => code.Code).Concat(Enum.GetNames(e)).Distinct(StringComparer.Ordinal))
                });
        }

        switch (form)
        {
            case StoredEnumForm.Code:
                if (f == RelationalColumnFamily.Text)
                    return Equality(new RelationalStoredEnumCodeCodec(type, codes, integer: false, fallback));
                if (f == RelationalColumnFamily.Integer && codes.All(static code =>
                        long.TryParse(code.Code, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)))
                    return Equality(new RelationalStoredEnumCodeCodec(type, codes, integer: true, fallback));
                return Refuse(SchemaInvestigationCodes.StoredEncodingFamily, new RelationalStoredRefusal
                {
                    Encoding = stored is { EnumForm: StoredEnumForm.Code }
                        ? $"{MemberEnumForm} = {StoredEnumForm.Code}"
                        : $"[{MemberStoredValue}] codes"
                });

            case StoredEnumForm.Number:
                if (Enum.GetUnderlyingType(e) == typeof(ulong)) return Refuse(SchemaInvestigationCodes.TypeIncompatible, null);
                return f switch
                {
                    RelationalColumnFamily.Integer or RelationalColumnFamily.Decimal =>
                        Coded(new RelationalEnumIntegerCodec(type, fallback), true, true, true, null),
                    RelationalColumnFamily.Text => Equality(new RelationalStoredEnumNumberTextCodec(type, fallback)),
                    _ => Refuse(SchemaInvestigationCodes.StoredEncodingFamily,
                        new RelationalStoredRefusal { Encoding = $"{MemberEnumForm} = {StoredEnumForm.Number}" })
                };

            case StoredEnumForm.Name:
                if (f != RelationalColumnFamily.Text)
                    return Refuse(SchemaInvestigationCodes.StoredEncodingFamily,
                        new RelationalStoredRefusal { Encoding = $"{MemberEnumForm} = {StoredEnumForm.Name}" });
                // The automatic text row: Koan's name form, and the Rank CASE keeps declared order.
                return fallback is null
                    ? new RelationalValueChoice(MappingValueShape.Scalar, null, true, true, true, false, false, null)
                    : Equality(new RelationalStoredEnumNameCodec(type, fallback));

            default:
                var basis = automatic();
                if (fallback is null || basis.IsRefused) return basis;
                return basis.Codec is RelationalEnumIntegerCodec
                    ? Coded(new RelationalEnumIntegerCodec(type, fallback), true, true, true, basis.Caveat)
                    : basis.Codec is null
                        ? Equality(new RelationalStoredEnumNameCodec(type, fallback))
                        : basis;
        }
    }

    // Null and Trim decorate the chosen base. A base with no codec gets the pass (or enum name) codec, which disables the
    // enum Rank CASE, so an enum base keeps equality only.
    private static RelationalValueChoice Wrap(
        RelationalValueChoice basis,
        StoredAttribute? stored,
        Type type,
        Type e,
        RelationalColumnFamily f)
    {
        if (stored is null || (stored.Null is null && !stored.Trim)) return basis;
        if (basis.Shape != MappingValueShape.Scalar)
            return Refuse(SchemaInvestigationCodes.StoredDeclarationInvalid,
                new RelationalStoredRefusal { Members = stored.Trim ? MemberTrim : MemberNull });

        var codec = basis.Codec ?? (e.IsEnum
            ? (IDataMappingCodec)new RelationalStoredEnumNameCodec(type, null)
            : new RelationalStoredPassCodec(type));
        var keepsOrder = basis.Codec is not null || !e.IsEnum;
        var equatable = basis.Equatable;
        var rangeable = basis.Rangeable && keepsOrder;
        var orderable = basis.Orderable && keepsOrder;
        var prefix = false;

        if (stored.Trim)
        {
            if (f != RelationalColumnFamily.Text)
                return Refuse(SchemaInvestigationCodes.StoredEncodingFamily,
                    new RelationalStoredRefusal { Encoding = $"{MemberTrim} = true" });
            codec = new RelationalStoredTrimCodec(codec);
            // Padding differs by store, so only a prefix match compares like the value.
            equatable = rangeable = orderable = false;
            prefix = true;
        }

        if (stored.Null is { } token)
        {
            // A token the column's physical type cannot hold is refused at bind, not by the driver at Save.
            try { codec = new RelationalStoredNullCodec(codec, token, stored.Trim); }
            catch (Exception error) when (error is FormatException or InvalidCastException or OverflowException)
            {
                return Refuse(SchemaInvestigationCodes.StoredDeclarationInvalid, new RelationalStoredRefusal { Members = MemberNull });
            }
        }

        // A declared encoding never keeps Sum/Avg (03a section 8): a null token would be added like a value.
        return new RelationalValueChoice(MappingValueShape.Scalar, codec, equatable, rangeable, orderable, Aggregable: false,
            CollectionQueryable: false, basis.Caveat)
        {
            NullComparable = stored.Null is null && basis.NullComparable,
            PrefixMatchable = prefix
        };
    }

    private static string BoolMembers(StoredAttribute stored) =>
        stored.True is not null && stored.False is not null ? MemberTrue + ListSeparator + MemberFalse
        : stored.True is not null ? MemberTrue
        : MemberFalse;

    private static bool IsTemporal(Type type) =>
        type == typeof(DateTime) || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(DateTimeOffset);

    private static bool HasOffset(string format) =>
        format.Contains('z', StringComparison.Ordinal) || format.Contains('K', StringComparison.Ordinal);

    private static bool IsIntegral(Type type) =>
        type == typeof(sbyte) || type == typeof(byte) || type == typeof(short) || type == typeof(ushort) ||
        type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong);

    private static RelationalValueChoice Equality(IDataMappingCodec codec) => Coded(codec, true, false, false, null);

    // Declared encodings never keep Sum/Avg: Min/Max ride on order (03a section 8, "Ag(Min/Max)").
    private static RelationalValueChoice Coded(
        IDataMappingCodec codec, bool equatable, bool rangeable, bool orderable, string? caveat) =>
        new(MappingValueShape.Scalar, codec, equatable, rangeable, orderable, Aggregable: false,
            CollectionQueryable: false, caveat);

    private static RelationalValueChoice Refuse(string code, RelationalStoredRefusal? detail) =>
        new(MappingValueShape.Scalar, null, false, false, false, false, false, null) { Refusal = code, Stored = detail };
}
