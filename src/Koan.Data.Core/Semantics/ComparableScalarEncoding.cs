using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;

namespace Koan.Data.Core;

/// <summary>
/// Canonical, order-preserving encodings for the composite scalars governed by the comparable-encoding
/// contract (DATA-0100), for any adapter that persists an entity as a JSON document and resolves a filter by
/// extracting JSON text/number. BOTH the write path (the <see cref="JsonConverters"/> here) and the filter
/// comparand (<see cref="EncodeComparand"/>) use the SAME canonical form, so a pushed comparison compares
/// like-for-like:
/// <list type="bullet">
///   <item><see cref="DateTimeOffset"/> → UTC-normalised fixed-width ISO-8601 TEXT (<c>…Z</c>).</item>
///   <item><see cref="TimeSpan"/> → <see cref="long"/> ticks (a JSON number).</item>
///   <item><see cref="DateOnly"/> → <c>yyyy-MM-dd</c> TEXT, <see cref="TimeOnly"/> → <c>HH:mm:ss.fffffff</c> TEXT.</item>
/// </list>
/// </summary>
public static class ComparableScalarEncoding
{
    // Fixed-width, invariant, UTC. 7 fractional digits == DateTime tick resolution -> lossless round-trip.
    private const string DateTimeOffsetUtcFormat = "yyyy-MM-ddTHH:mm:ss.fffffff'Z'";
    private const string DateOnlyFormat = "yyyy-MM-dd";
    private const string TimeOnlyFormat = "HH:mm:ss.fffffff";

    public static string Format(DateTimeOffset value)
        => value.ToUniversalTime().ToString(DateTimeOffsetUtcFormat, CultureInfo.InvariantCulture);

    public static string Format(DateOnly value) => value.ToString(DateOnlyFormat, CultureInfo.InvariantCulture);
    public static string Format(TimeOnly value) => value.ToString(TimeOnlyFormat, CultureInfo.InvariantCulture);

    /// <summary>
    /// Maps a filter comparand to the same canonical store form the write path produces, so a pushed
    /// comparison is like-for-like. Types the contract does not govern pass through unchanged.
    /// </summary>
    public static object? EncodeComparand(object? value) => value switch
    {
        DateTimeOffset dto => Format(dto),
        TimeSpan ts => ts.Ticks,
        DateOnly d => Format(d),
        TimeOnly t => Format(t),
        Enum enumeration => Koan.Data.Abstractions.EnumStorageEncoding.Format(enumeration),
        _ => value,
    };

    // In System.Text.Json, registering a JsonConverter<T> for struct T automatically handles Nullable<T>.
    private static readonly JsonConverter _dateTimeOffset = new DateTimeOffsetUtcConverter();
    private static readonly JsonConverter _timeSpan = new TimeSpanTicksConverter();
    private static readonly JsonConverter _dateOnly = new DateOnlyTextConverter();
    private static readonly JsonConverter _timeOnly = new TimeOnlyTextConverter();

    /// <summary>The shared canonical converters adapters add to their <see cref="JsonSerializerOptions"/>.</summary>
    public static JsonConverter[] JsonConverters() => [_dateTimeOffset, _timeSpan, _dateOnly, _timeOnly];

    /// <summary>
    /// Registers the canonical temporal converters onto <paramref name="options"/> without adding managed-field or
    /// polymorphic modifiers.
    /// </summary>
    public static JsonSerializerOptions ApplyConverters(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        AddIfMissing(options, _dateTimeOffset);
        AddIfMissing(options, _timeSpan);
        AddIfMissing(options, _dateOnly);
        AddIfMissing(options, _timeOnly);
        return options;
    }

    /// <summary>
    /// Registers the canonical converters, managed-field modifiers, and Entity-family polymorphism onto
    /// <paramref name="options"/>, preserving the caller's naming policy.
    /// </summary>
    public static JsonSerializerOptions Apply(
        JsonSerializerOptions options,
        IEnumerable<DataScopeField>? scopeFields = null)
    {
        ApplyConverters(options);
        return EntityJsonSerialization.Apply(options, scopeFields);
    }

    private static void AddIfMissing(JsonSerializerOptions options, JsonConverter converter)
    {
        var converterType = converter.GetType();
        if (!options.Converters.Any(c => c.GetType() == converterType))
            options.Converters.Add(converter);
    }

    private sealed class DateTimeOffsetUtcConverter : JsonConverter<DateTimeOffset>
    {
        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
            => writer.WriteStringValue(Format(value));

        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                var raw = reader.GetString()!;
                return DateTimeOffset.Parse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
            }

            if (reader.TryGetDateTimeOffset(out var dto))
                return dto.ToUniversalTime();

            throw new JsonException($"Expected DateTimeOffset string token, got '{reader.TokenType}'.");
        }
    }

    private sealed class TimeSpanTicksConverter : JsonConverter<TimeSpan>
    {
        public override void Write(Utf8JsonWriter writer, TimeSpan value, JsonSerializerOptions options)
            => writer.WriteNumberValue(value.Ticks);

        public override TimeSpan Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var ticks))
                return new TimeSpan(ticks);

            if (reader.TokenType == JsonTokenType.String)
                return TimeSpan.Parse(reader.GetString()!, CultureInfo.InvariantCulture); // tolerate legacy "1.00:00:00"

            throw new JsonException($"Expected TimeSpan ticks number or string token, got '{reader.TokenType}'.");
        }
    }

    private sealed class DateOnlyTextConverter : JsonConverter<DateOnly>
    {
        public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options)
            => writer.WriteStringValue(Format(value));

        public override DateOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                var raw = reader.GetString()!;
                if (DateOnly.TryParseExact(raw, DateOnlyFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
                    return exact;
                if (DateOnly.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                    return parsed;
                return DateOnly.FromDateTime(DateTime.Parse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
            }

            throw new JsonException($"Expected DateOnly string token, got '{reader.TokenType}'.");
        }
    }

    private sealed class TimeOnlyTextConverter : JsonConverter<TimeOnly>
    {
        public override void Write(Utf8JsonWriter writer, TimeOnly value, JsonSerializerOptions options)
            => writer.WriteStringValue(Format(value));

        public override TimeOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                var raw = reader.GetString()!;
                if (TimeOnly.TryParseExact(raw, TimeOnlyFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
                    return exact;
                if (TimeOnly.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                    return parsed;
                return TimeOnly.FromDateTime(DateTime.Parse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
            }

            throw new JsonException($"Expected TimeOnly string token, got '{reader.TokenType}'.");
        }
    }
}
