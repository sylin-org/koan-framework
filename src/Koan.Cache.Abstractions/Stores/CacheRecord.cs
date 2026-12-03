using System;

namespace Koan.Cache.Abstractions.Stores;

/// <summary>What a store returns for a key: the bytes it was given, unchanged, and the instant it was given with them.</summary>
/// <param name="Bytes">The record, opaque to the store.</param>
/// <param name="RemoveAt">The <see cref="CacheDeadline.At"/> the record was written or expired with; null for never.</param>
public readonly record struct CacheRecord(ReadOnlyMemory<byte> Bytes, DateTimeOffset? RemoveAt);

/// <summary>
/// The one instant a store honours, built by the cache layer on the host clock: <see cref="At"/> is the instant to
/// store and return, <see cref="After"/> the same instant as a duration from when it was built, for a backend that
/// expires by duration. A store never reads a clock.
/// </summary>
public readonly record struct CacheDeadline
{
    internal CacheDeadline(DateTimeOffset at, TimeSpan after)
    {
        At = at;
        After = after;
    }

    /// <summary>The instant, on the host clock, after which no reader may see the record.</summary>
    public DateTimeOffset At { get; }

    /// <summary>The same instant as a duration from when the layer built it; positive.</summary>
    public TimeSpan After { get; }
}
