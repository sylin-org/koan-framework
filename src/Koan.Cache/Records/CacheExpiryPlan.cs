using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;

namespace Koan.Cache.Records;

/// <summary>What a read finds a record to be, on the host clock.</summary>
internal enum CacheFreshness
{
    /// <summary>Within its freshness: served.</summary>
    Fresh,

    /// <summary>Past its freshness, within the stale window the writer allowed and the reader asked for: served.</summary>
    Stale,

    /// <summary>Past its freshness and not served to this reader; kept for a reader that allows staleness.</summary>
    Expired,

    /// <summary>Past the instant the store was given: no reader may see it.</summary>
    Gone
}

/// <summary>
/// The expiry of one record (cache layer 5, T2), as the layer writes it into the record's header. Freshness moves with
/// the store's instant: fresh until <c>RemoveAt - StaleFor</c>. A sliding entry is moved forward on each fresh read,
/// never past <see cref="Limit"/>, the absolute bound its writer set. Every instant is on the host clock.
/// </summary>
/// <param name="Sliding">The sliding window; null when the entry does not slide.</param>
/// <param name="StaleFor">How long past its freshness the entry may still be served to a reader that allows it.</param>
/// <param name="Limit">The absolute bound on a sliding entry; null when there is none.</param>
/// <param name="LocalTtl">The writer's Local-tier TTL, kept so a backfill from the Remote tier honours it.</param>
internal readonly record struct CacheExpiryPlan(TimeSpan? Sliding, TimeSpan? StaleFor, DateTimeOffset? Limit, TimeSpan? LocalTtl)
{
    /// <summary>The plan for a write, and the end of the new entry's freshness (null: never).</summary>
    public static (CacheExpiryPlan Plan, DateTimeOffset? FreshUntil) For(CacheWriteOptions options, DateTimeOffset now)
    {
        var absolute = Positive(options.AbsoluteTtl);
        var sliding = Positive(options.SlidingTtl);
        DateTimeOffset? freshUntil = (absolute, sliding) switch
        {
            ({ } a, { } s) => now + (s < a ? s : a),
            ({ } a, null) => now + a,
            (null, { } s) => now + s,
            _ => null
        };
        var limit = absolute is { } bound && sliding is not null ? now + bound : (DateTimeOffset?)null;
        var staleFor = freshUntil is null ? null : Positive(options.AllowStaleFor);
        return (new CacheExpiryPlan(sliding, staleFor, limit, Positive(options.L1AbsoluteTtl)), freshUntil);
    }

    /// <summary>The instant the store is given for an entry fresh until <paramref name="freshUntil"/>.</summary>
    public DateTimeOffset? RemoveAt(DateTimeOffset? freshUntil) => freshUntil is { } fresh ? fresh + (StaleFor ?? TimeSpan.Zero) : null;

    /// <summary>The end of freshness of an entry the store keeps until <paramref name="removeAt"/>.</summary>
    public DateTimeOffset? FreshUntil(DateTimeOffset? removeAt) => removeAt is { } at ? at - (StaleFor ?? TimeSpan.Zero) : null;

    /// <summary>What the entry is to a reader at <paramref name="now"/> that allows <paramref name="readerStale"/>.</summary>
    public CacheFreshness Judge(DateTimeOffset? removeAt, DateTimeOffset now, TimeSpan? readerStale)
    {
        if (removeAt is not { } at) return CacheFreshness.Fresh;
        if (now >= at) return CacheFreshness.Gone;
        var fresh = FreshUntil(at)!.Value;
        if (now < fresh) return CacheFreshness.Fresh;
        if (Positive(readerStale) is not { } allowed) return CacheFreshness.Expired;
        return now < fresh + allowed ? CacheFreshness.Stale : CacheFreshness.Expired;
    }

    /// <summary>The new instant for a fresh read of a sliding entry; null when the entry does not slide.</summary>
    public DateTimeOffset? Slide(DateTimeOffset now)
    {
        if (Sliding is not { } window) return null;
        var fresh = now + window;
        if (Limit is { } limit && limit < fresh) fresh = limit;
        return RemoveAt(fresh);
    }

    /// <summary>
    /// The plan and freshness after a touch at <paramref name="now"/>: <paramref name="ttl"/> becomes the absolute
    /// expiry; null removes it, keeping the sliding window and the stale window.
    /// </summary>
    public (CacheExpiryPlan Plan, DateTimeOffset? FreshUntil) Touch(TimeSpan? ttl, DateTimeOffset now)
    {
        var absolute = Positive(ttl);
        if (absolute is not { } bound)
            return (this with { Limit = null }, Sliding is { } slide ? now + slide : null);
        if (Sliding is { } window)
            return (this with { Limit = now + bound }, now + (window < bound ? window : bound));
        return (this with { Limit = null }, now + bound);
    }

    /// <summary>The deadline a store is given for <paramref name="removeAt"/>, built at <paramref name="now"/>; null for
    /// never. A deadline already passed has a zero duration.</summary>
    public static CacheDeadline? Deadline(DateTimeOffset? removeAt, DateTimeOffset now)
        => removeAt is { } at ? new CacheDeadline(at, at > now ? at - now : TimeSpan.Zero) : null;

    private static TimeSpan? Positive(TimeSpan? value) => value is { } span && span > TimeSpan.Zero ? span : null;
}
