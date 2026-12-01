namespace Koan.Data.Abstractions.Annotations;

/// <summary>The unit of an integral epoch column declared with <c>[Stored(Epoch = ...)]</c> (DATA-0183).</summary>
public enum StoredEpoch
{
    /// <summary>No epoch encoding is declared.</summary>
    None = 0,

    /// <summary>Whole seconds since 1970-01-01T00:00:00Z.</summary>
    Seconds = 1,

    /// <summary>Whole milliseconds since 1970-01-01T00:00:00Z.</summary>
    Milliseconds = 2
}
