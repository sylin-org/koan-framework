using System.Globalization;
using System.Text;
using Koan.Data.Abstractions.Diagnostics;

namespace Koan.Data.Abstractions;

/// <summary>A row value the binding's declared or automatic encoding does not recognize (DATA-0183). The message names
/// the Entity, the source, the row key, the property and the column, never the value: Koan.Web copies an
/// <see cref="InvalidOperationException"/> message into a Problem and Koan.Mcp into an execution error, and every logger
/// writes it. The value is kept, truncated and with control characters escaped, only in <see cref="StoredValue"/>, for an
/// application <c>catch</c> or a debugger.</summary>
public sealed class StoredValueException : InvalidOperationException
{
    /// <summary>The most characters of the stored value <see cref="StoredValue"/> keeps.</summary>
    public const int MaximumValueLength = 64;

    /// <summary>Reports that <paramref name="column"/> of row <paramref name="rowKey"/> holds a value the encoding of
    /// <paramref name="property"/> does not recognize.</summary>
    /// <param name="entity">The Entity's short name.</param>
    /// <param name="source">The source the Entity's route resolves to.</param>
    /// <param name="rowKey">The row's key, as text.</param>
    /// <param name="property">The property whose encoding refused the value.</param>
    /// <param name="column">The column, in catalog spelling.</param>
    /// <param name="storedValue">The raw stored value, as text. Never part of the message.</param>
    /// <param name="inner">The mapping failure, which must not carry the value in its own message or inner chain.</param>
    public StoredValueException(
        string entity,
        string source,
        string rowKey,
        string property,
        string column,
        string storedValue,
        Exception? inner)
        : base(
            $"{SchemaInvestigationCodes.StoredValueUnrecognized}: {entity} row {Escape(rowKey)} on source '{source}': " +
            $"column {column} holds a value the encoding of {entity}.{property} does not recognize " +
            $"(StoredValueException.StoredValue holds it, truncated). Correct the row, extend [Stored(...)] on {property}, " +
            "or declare Fallback.",
            inner)
    {
        Entity = entity;
        SourceName = source;
        RowKey = rowKey;
        Property = property;
        Column = column;
        StoredValue = Escape(Truncate(storedValue));
    }

    /// <summary>The Entity's short name.</summary>
    public string Entity { get; }

    /// <summary>The source the Entity's route resolves to.</summary>
    public string SourceName { get; }

    /// <summary>The row's key, as text.</summary>
    public string RowKey { get; }

    /// <summary>The property whose encoding refused the value.</summary>
    public string Property { get; }

    /// <summary>The column, in catalog spelling.</summary>
    public string Column { get; }

    /// <summary>The stored value, truncated to <see cref="MaximumValueLength"/> characters with control characters
    /// escaped. Never part of <see cref="Exception.Message"/>.</summary>
    public string StoredValue { get; }

    /// <summary>The stable code, <see cref="SchemaInvestigationCodes.StoredValueUnrecognized"/>.</summary>
    public string Code => SchemaInvestigationCodes.StoredValueUnrecognized;

    private static string Truncate(string? value)
    {
        if (value is null)
        {
            return string.Empty;
        }

        if (value.Length <= MaximumValueLength)
        {
            return value;
        }

        var length = char.IsHighSurrogate(value[MaximumValueLength - 1]) ? MaximumValueLength - 1 : MaximumValueLength;
        return value[..length];
    }

    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value ?? string.Empty;
        }

        var escaped = false;
        foreach (var character in value)
        {
            if (char.IsControl(character))
            {
                escaped = true;
                break;
            }
        }

        if (!escaped)
        {
            return value;
        }

        var builder = new StringBuilder(value.Length + 8);
        foreach (var character in value)
        {
            if (char.IsControl(character))
            {
                builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
            }
            else
            {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }
}
