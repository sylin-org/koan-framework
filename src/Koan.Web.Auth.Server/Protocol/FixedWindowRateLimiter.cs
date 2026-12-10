using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Koan.Web.Auth.Server.Protocol;

/// <summary>
/// SEC-0006 D5/D8 — a minimal in-process fixed-window rate limiter for the open, unauthenticated endpoints
/// (dynamic registration, device-code verification). A single DI singleton serves all callers. Per-key counters
/// reset each window; increments are atomic per key (a lock on the per-key counter), so concurrent requests for
/// the same key cannot over-admit. The key space is bounded by a hard ceiling plus a once-per-window prune so an attacker rotating
/// source IPs cannot grow it without limit. Per-node (not distributed) — sufficient against an open-endpoint flood.
/// </summary>
public sealed class FixedWindowRateLimiter
{
    private const int KeyCeiling = 10_000;
    private const int Ipv6PrefixBytes = 8;
    private readonly ConcurrentDictionary<string, Counter> _buckets = new(StringComparer.Ordinal);
    private long _lastPruneTicks;

    /// <summary>The key a source address is limited under: an IPv4 address as itself, an IPv6 address as its /64 (one
    /// subscriber owns a whole /64, so rotating inside it must not mint a fresh allowance), an unknown one as "unknown".</summary>
    public static string SourceKey(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();
        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        bytes[Ipv6PrefixBytes..].Clear();
        return new IPAddress(bytes).ToString() + "/64";
    }

    /// <summary>True if the call is within <paramref name="limit"/> for the current <paramref name="window"/>; false to throttle.</summary>
    public bool TryAcquire(string key, int limit, TimeSpan window, DateTimeOffset now)
    {
        if (limit <= 0) return true;
        Prune(now, window);

        // The key space has a hard ceiling: once it is full of live windows a new source is throttled, never stored.
        if (!_buckets.TryGetValue(key, out var counter))
        {
            if (_buckets.Count >= KeyCeiling) return false;
            counter = _buckets.GetOrAdd(key, _ => new Counter(now));
        }
        lock (counter)
        {
            if (now - counter.Start >= window) { counter.Start = now; counter.Count = 0; }
            counter.Count++;
            return counter.Count <= limit;
        }
    }

    // At most one scan per window, however many callers arrive: admission stays O(1) under a source-rotating flood.
    private void Prune(DateTimeOffset now, TimeSpan window)
    {
        if (_buckets.Count < KeyCeiling / 2) return;
        var last = Interlocked.Read(ref _lastPruneTicks);
        if (now.UtcTicks - last < window.Ticks) return;
        if (Interlocked.CompareExchange(ref _lastPruneTicks, now.UtcTicks, last) != last) return;
        foreach (var kvp in _buckets)
            if (now - kvp.Value.Start >= window)
                _buckets.TryRemove(kvp.Key, out _);
    }

    private sealed class Counter
    {
        public DateTimeOffset Start;
        public int Count;
        public Counter(DateTimeOffset start) => Start = start;
    }
}
