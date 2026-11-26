using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Core.Json;

namespace Koan.Data.Abstractions;

/// <summary>String representation shared by Entity persistence, mapping and query comparands.</summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public static class EnumStorageEncoding
{
    private static readonly ConcurrentDictionary<Type, IReadOnlyList<KeyValuePair<string, decimal>>> Orders = new();

    /// <summary>
    /// Shared strict <see cref="JsonConverterFactory"/> that encodes enums by name/alias/flags and rejects
    /// integer tokens and numeric strings with <see cref="JsonException"/>.
    /// </summary>
    public static JsonConverterFactory ConverterFactory { get; } = new EnumStorageJsonConverterFactory();

    /// <summary>Preserves declared names, EnumMember/JsonStringEnumMemberName aliases and named flag combinations; rejects unnamed values.</summary>
    public static string Format(Enum value) => KoanEnumJsonConverterFactory.FormatValue(value);

    /// <summary>Reads the same names used by persistence without treating a numeric string as an enum name.</summary>
    public static object Parse(string value, Type enumType) => KoanEnumJsonConverterFactory.ParseValue(value, enumType);

    /// <summary>Declared name-to-rank mapping for native ordering without changing stored strings.</summary>
    public static IReadOnlyList<KeyValuePair<string, decimal>> OrderedValues(Type enumType)
    {
        ArgumentNullException.ThrowIfNull(enumType);
        enumType = Nullable.GetUnderlyingType(enumType) ?? enumType;
        if (!enumType.IsEnum) throw new ArgumentException("An enum type is required.", nameof(enumType));
        if (enumType.IsDefined(typeof(FlagsAttribute), inherit: false))
            throw new NotSupportedException("Native ordering of string-encoded flag combinations is not supported. Order by a separate numeric business field.");
        return Orders.GetOrAdd(enumType, static type => Array.AsReadOnly(Enum.GetValues(type).Cast<Enum>()
            .Select(value => new KeyValuePair<string, decimal>(Format(value),
                Convert.ToDecimal(value, CultureInfo.InvariantCulture)))
            .DistinctBy(static pair => pair.Key).ToArray()));
    }

    private sealed class EnumStorageJsonConverterFactory : JsonConverterFactory
    {
        private static readonly KoanEnumJsonConverterFactory Inner = new(allowIntegerValues: false);

        public override bool CanConvert(Type typeToConvert) => Inner.CanConvert(typeToConvert);

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
            => Inner.CreateConverter(typeToConvert, options);
    }
}
