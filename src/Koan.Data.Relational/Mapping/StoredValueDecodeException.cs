namespace Koan.Data.Relational.Mapping;

/// <summary>
/// A stored value a Columns codec does not recognize (DATA-0183, 03a section 8). The message is a constant and the raw
/// value is kept only in <see cref="RawValue"/>; there is never an inner exception, because an inner message reaches
/// <c>ToString()</c> and so every log that records the exception (04 section 2). The hydrate wrap (03b section N) turns
/// it into the public <c>StoredValueException</c>, which names the row key and the column.
/// </summary>
internal sealed class StoredValueDecodeException : InvalidCastException
{
    /// <summary>The only message this exception ever carries.</summary>
    internal const string Unrecognized = "The stored value is not recognized by the declared encoding.";

    public StoredValueDecodeException(object? raw)
        : base(Unrecognized)
    {
        RawValue = raw;
    }

    /// <summary>The physical value as the driver returned it. Never formatted into any message.</summary>
    public object? RawValue { get; }
}
