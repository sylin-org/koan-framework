using System.Collections.Concurrent;
using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;

namespace Koan.Web.Controllers;

/// <summary>Cached response snapshot for <c>Idempotency-Key</c> replay.</summary>
public sealed record CommandIdempotencyResponse(
    int StatusCode,
    string ContentType,
    byte[] Body);

public enum CommandIdempotencyAcquireStatus
{
    Acquired,
    Replay,
    InProgress,
    Conflict
}

public sealed record CommandIdempotencyAcquireResult(
    CommandIdempotencyAcquireStatus Status,
    CommandIdempotencyResponse? ReplayResponse = null);

/// <summary>
/// Tracks in-flight and completed <c>Idempotency-Key</c> executions for auto-projected <c>[Command]</c> endpoints.
/// </summary>
public interface ICommandIdempotencyStore
{
    ValueTask<CommandIdempotencyAcquireResult> TryAcquireAsync(
        string key,
        string payloadHash,
        TimeSpan ttl,
        CancellationToken ct = default);

    ValueTask CompleteAsync(
        string key,
        string payloadHash,
        CommandIdempotencyResponse response,
        TimeSpan ttl,
        CancellationToken ct = default);

    ValueTask AbandonAsync(
        string key,
        string payloadHash,
        CancellationToken ct = default);
}

/// <summary>
/// Default <see cref="ICommandIdempotencyStore"/> backed by a bounded in-memory <see cref="ConcurrentDictionary{TKey,TValue}"/>
/// and optional <see cref="ICacheClient"/> for cross-instance replay.
/// </summary>
internal sealed class DefaultCommandIdempotencyStore : ICommandIdempotencyStore
{
    private const int DefaultMaxEntries = 8192;
    private static readonly TimeSpan InFlightLease = TimeSpan.FromMinutes(5);

    private readonly ICacheClient? _cache;
    private readonly TimeProvider _timeProvider;
    private readonly int _maxEntries;
    private readonly ConcurrentDictionary<string, IdempotencyEntry> _entries = new(StringComparer.Ordinal);
    private readonly Lock _sync = new();

    public DefaultCommandIdempotencyStore(ICacheClient? cache = null, TimeProvider? timeProvider = null)
        : this(cache, timeProvider, DefaultMaxEntries)
    {
    }

    internal DefaultCommandIdempotencyStore(ICacheClient? cache, TimeProvider? timeProvider, int maxEntries)
    {
        _cache = cache;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _maxEntries = Math.Max(16, maxEntries);
    }

    public async ValueTask<CommandIdempotencyAcquireResult> TryAcquireAsync(
        string key,
        string payloadHash,
        TimeSpan ttl,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadHash);

        var now = _timeProvider.GetUtcNow();
        var effectiveTtl = ttl > TimeSpan.Zero ? ttl : TimeSpan.FromSeconds(1);

        lock (_sync)
        {
            if (_entries.TryGetValue(key, out var existing) && existing.ExpiresAt > now)
            {
                if (!string.Equals(existing.PayloadHash, payloadHash, StringComparison.Ordinal))
                {
                    return new CommandIdempotencyAcquireResult(CommandIdempotencyAcquireStatus.Conflict);
                }

                if (existing.IsInFlight)
                {
                    return new CommandIdempotencyAcquireResult(CommandIdempotencyAcquireStatus.InProgress);
                }

                return new CommandIdempotencyAcquireResult(CommandIdempotencyAcquireStatus.Replay, existing.Response);
            }

            EvictIfNeeded(now);
            _entries[key] = new IdempotencyEntry(
                PayloadHash: payloadHash,
                IsInFlight: true,
                Response: null,
                CreatedAt: now,
                ExpiresAt: now.Add(InFlightLease));
        }

        if (_cache is not null)
        {
            try
            {
                var cached = await _cache.GetAsync<CachedIdempotencyRecord>(
                    CacheKeyFor(key),
                    new CacheEntryOptions { AbsoluteTtl = effectiveTtl },
                    ct).ConfigureAwait(false);

                if (cached is not null && cached.ExpiresAt > now)
                {
                    var response = new CommandIdempotencyResponse(
                        cached.StatusCode,
                        cached.ContentType,
                        Convert.FromBase64String(cached.BodyBase64));

                    lock (_sync)
                    {
                        _entries[key] = new IdempotencyEntry(
                            PayloadHash: cached.PayloadHash,
                            IsInFlight: false,
                            Response: response,
                            CreatedAt: now,
                            ExpiresAt: cached.ExpiresAt);
                    }

                    if (!string.Equals(cached.PayloadHash, payloadHash, StringComparison.Ordinal))
                    {
                        return new CommandIdempotencyAcquireResult(CommandIdempotencyAcquireStatus.Conflict);
                    }

                    return new CommandIdempotencyAcquireResult(CommandIdempotencyAcquireStatus.Replay, response);
                }
            }
            catch
            {
                await AbandonAsync(key, payloadHash, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }

        return new CommandIdempotencyAcquireResult(CommandIdempotencyAcquireStatus.Acquired);
    }

    public async ValueTask CompleteAsync(
        string key,
        string payloadHash,
        CommandIdempotencyResponse response,
        TimeSpan ttl,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadHash);
        ArgumentNullException.ThrowIfNull(response);

        var now = _timeProvider.GetUtcNow();
        var effectiveTtl = ttl > TimeSpan.Zero ? ttl : TimeSpan.FromSeconds(1);
        var expiresAt = now.Add(effectiveTtl);

        lock (_sync)
        {
            EvictIfNeeded(now);
            _entries[key] = new IdempotencyEntry(
                PayloadHash: payloadHash,
                IsInFlight: false,
                Response: response,
                CreatedAt: now,
                ExpiresAt: expiresAt);
        }

        if (_cache is not null)
        {
            var record = new CachedIdempotencyRecord(
                payloadHash,
                response.StatusCode,
                response.ContentType,
                Convert.ToBase64String(response.Body),
                expiresAt);

            await _cache.SetAsync(
                CacheKeyFor(key),
                record,
                new CacheEntryOptions { AbsoluteTtl = effectiveTtl },
                ct).ConfigureAwait(false);
        }
    }

    public ValueTask AbandonAsync(string key, string payloadHash, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return ValueTask.CompletedTask;
        }

        lock (_sync)
        {
            if (_entries.TryGetValue(key, out var existing)
                && existing.IsInFlight
                && string.Equals(existing.PayloadHash, payloadHash, StringComparison.Ordinal))
            {
                _entries.TryRemove(key, out _);
            }
        }

        return ValueTask.CompletedTask;
    }

    private void EvictIfNeeded(DateTimeOffset now)
    {
        if (_entries.Count < _maxEntries)
        {
            return;
        }

        foreach (var kv in _entries)
        {
            if (kv.Value.ExpiresAt <= now)
            {
                _entries.TryRemove(kv.Key, out _);
            }
        }

        if (_entries.Count < _maxEntries)
        {
            return;
        }

        var toRemove = _entries
            .OrderBy(static kv => kv.Value.IsInFlight ? DateTimeOffset.MaxValue : kv.Value.CreatedAt)
            .Take(Math.Max(1, _entries.Count - _maxEntries + (_maxEntries / 8)))
            .Select(static kv => kv.Key)
            .ToArray();

        foreach (var key in toRemove)
        {
            _entries.TryRemove(key, out _);
        }
    }

    private static CacheKey CacheKeyFor(string key) => new($"koan:cmd:idem:{key}");

    private sealed record IdempotencyEntry(
        string PayloadHash,
        bool IsInFlight,
        CommandIdempotencyResponse? Response,
        DateTimeOffset CreatedAt,
        DateTimeOffset ExpiresAt);

    private sealed record CachedIdempotencyRecord(
        string PayloadHash,
        int StatusCode,
        string ContentType,
        string BodyBase64,
        DateTimeOffset ExpiresAt);
}
