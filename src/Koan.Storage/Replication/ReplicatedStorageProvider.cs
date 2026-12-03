using System.Runtime.CompilerServices;
using Koan.Core.Capabilities;
using Koan.Core.Failures;
using Koan.Storage.Abstractions;
using Koan.Storage.Streams;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.Storage.Replication;

/// <summary>
/// Composes two <see cref="IBlobStore"/> instances (cache + durable) into a
/// replicated storage provider with write-through, pull-through, background sync,
/// and watermark-based eviction.
///
/// Provider-agnostic: works with any IBlobStore pair (local+S3, local+local, etc.).
/// </summary>
public sealed class ReplicatedStorageProvider : IBlobStore, IRangedRead, IListOperations, IDisposable
{
    private readonly IBlobStore _cache;
    private readonly IBlobStore _durable;
    private readonly IRangedRead? _cacheRange;
    private readonly IRangedRead? _durableRange;
    private readonly IListOperations? _durableList;
    private readonly string _container;
    private readonly LocalCacheOptions _cacheOptions;
    private readonly ILogger _logger;

    private readonly StorageManifest _manifest = new();
    private readonly SyncJournal _journal = new();

    private readonly CancellationTokenSource _cts = new();
    private readonly Task _syncTask;

    private readonly string _manifestPath;
    private readonly string _journalPath;

    private bool _disposed;
    private bool _manifestPopulated;

    private static readonly TimeSpan SyncInterval = TimeSpan.FromSeconds(5);

    public ReplicatedStorageProvider(
        IBlobStore cache,
        IBlobStore durable,
        string container,
        LocalCacheOptions? cacheOptions = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(durable);
        ArgumentException.ThrowIfNullOrWhiteSpace(container);

        _cache = cache;
        _durable = durable;
        _cacheRange = CapabilityBinding.Of(cache).Get<IRangedRead>();
        _durableRange = CapabilityBinding.Of(durable).Get<IRangedRead>();
        _durableList = CapabilityBinding.Of(durable).Get<IListOperations>();
        _container = container;
        _cacheOptions = cacheOptions ?? new LocalCacheOptions();
        _logger = logger ?? NullLogger.Instance;

        _manifestPath = Path.Combine(".Koan", "storage-manifest", $"{container}.jsonl");
        _journalPath = Path.Combine(".Koan", "storage-sync", container, "journal.jsonl");

        // Load persisted state (fire-and-forget — manifest/journal populate before first sync)
        _ = Initialize();

        _syncTask = Task.Run(() => BackgroundSyncLoop(_cts.Token));
    }

    public string Name => $"replicated:{_cache.Name}:{_durable.Name}";
    public StorageProviderPlacement Placement => StorageProviderPlacement.Composite;

    // A key either tier would refuse is refused before either sees it: the stricter of the two key rules.
    public StorageNames Names => _names ??= new StorageNames
    {
        Keys = new()
        {
            MaxBytes = Math.Min(_cache.Names.Keys.MaxBytes, _durable.Names.Keys.MaxBytes),
            Forbidden = string.Concat(_cache.Names.Keys.Forbidden, _durable.Names.Keys.Forbidden)
        }
    };

    private StorageNames? _names;

    // ── Write flow ────────────────────────────────────────────────

    public async Task Write(ContainerName container, ObjectKey key, Stream content, string? contentType, CancellationToken ct = default)
    {
        var (cache, durable) = Tiers(container, key);

        // Write to cache synchronously (from caller's perspective)
        await _cache.Write(cache.Container, cache.Key, content, contentType, ct);

        // Determine size for manifest
        long size = 0;
        if (content.CanSeek)
        {
            // NotSupportedException only: Length is an optional stream capability; a cache
            // Head below recovers the real size. Any other failure is a real I/O error.
            try { size = content.Length; } catch (NotSupportedException) { /* recovered via cache Head */ }
        }

        if (size == 0)
        {
            var stat = await _cache.Head(cache.Container, cache.Key, ct);
            if (stat?.Length is long len) size = len;
        }

        // Update manifest: cached but not yet synced
        _manifest.Set(new ManifestEntry
        {
            Key = key.Value,
            Size = size,
            Cached = true,
            Synced = false,
            LastAccess = DateTimeOffset.UtcNow
        });

        // Append to sync journal
        _journal.Append(new SyncJournalEntry
        {
            Op = SyncOperationType.Put,
            Container = container.Logical,
            Key = key.Value,
            Timestamp = DateTimeOffset.UtcNow
        }, _journalPath);

        _logger.LogDebug("Replicated: wrote {Key} to cache, queued for sync", key);
    }

    // ── Read flow ─────────────────────────────────────────────────

    public async Task<Stream> OpenRead(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        var (cache, durable) = Tiers(container, key);

        // Try cache first
        try
        {
            var stream = await _cache.OpenRead(cache.Container, cache.Key, ct);

            // Update last access in manifest
            var existing = _manifest.Get(key.Value);
            if (existing is not null)
                _manifest.Set(existing with { LastAccess = DateTimeOffset.UtcNow });

            return stream;
        }
        catch (Exception ex) when (Missing(_cache, ex))
        {
            // Cache miss — fall through to durable
        }

        // Try durable
        Stream durableStream;
        try
        {
            durableStream = await _durable.OpenRead(durable.Container, durable.Key, ct);
        }
        catch (Exception ex) when (Missing(_durable, ex))
        {
            throw new AdapterFailureException(
                AdapterFailureKind.NotFound,
                nativeCode: null,
                retrySafe: false,
                $"'{key}' in container '{container.Logical}' is in neither the cache nor the durable store.",
                innerException: ex);
        }

        // Pull-through: copy from durable into cache
        var pulled = await PullThrough(cache.Container, cache.Key, durableStream, ct);

        _logger.LogDebug("Replicated: pull-through for {Key} from durable to cache", key);

        return pulled;
    }

    public async Task<(Stream Stream, long? Length)> OpenReadRange(ContainerName container, ObjectKey key, long from, long? to, CancellationToken ct = default)
    {
        var (cache, durable) = Tiers(container, key);

        // Try cache first
        try
        {
            var result = await CacheRange().OpenReadRange(cache.Container, cache.Key, from, to, ct);

            var existing = _manifest.Get(key.Value);
            if (existing is not null)
                _manifest.Set(existing with { LastAccess = DateTimeOffset.UtcNow });

            return result;
        }
        catch (Exception ex) when (Missing(_cache, ex))
        {
            // fall through
        }

        // Fall back to durable
        return await (_durableRange ?? throw NoRange(_durable)).OpenReadRange(durable.Container, durable.Key, from, to, ct);
    }

    // ── Delete flow ───────────────────────────────────────────────

    public async Task<bool> Delete(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        var (cache, _) = Tiers(container, key);

        // Delete from cache (ignore if missing)
        try
        {
            await _cache.Delete(cache.Container, cache.Key, ct);
        }
        catch (Exception ex) when (Missing(_cache, ex))
        {
            // Expected when file is not cached
        }

        // Remove from manifest
        _manifest.Remove(key.Value);

        // Append delete to journal for background sync to durable
        _journal.Append(new SyncJournalEntry
        {
            Op = SyncOperationType.Delete,
            Container = container.Logical,
            Key = key.Value,
            Timestamp = DateTimeOffset.UtcNow
        }, _journalPath);

        _logger.LogDebug("Replicated: deleted {Key} from cache, queued durable delete", key);
        return true;
    }

    // ── Head ──────────────────────────────────────────────────────

    public async Task<ObjectStat?> Head(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        var (cache, durable) = Tiers(container, key);

        // Try cache first
        {
            try
            {
                var stat = await _cache.Head(cache.Container, cache.Key, ct);
                if (stat is not null)
                {
                    UpdateManifestFromStat(key.Value, stat, cached: true);
                    return stat;
                }
            }
            catch (Exception ex)
            {
                // Cache Head failed — fall through to durable. Kept broad on purpose so any
                // cache fault still degrades to durable, but no longer silently.
                _logger.LogDebug(ex, "Replicated: cache Head failed for {Key}, falling back to durable", key);
            }
        }

        // Try durable
        try
        {
            var stat = await _durable.Head(durable.Container, durable.Key, ct);
            if (stat is not null)
            {
                UpdateManifestFromStat(key.Value, stat, cached: false);
                return stat;
            }
        }
        catch (Exception ex) when (Missing(_durable, ex))
        {
            // Neither tier has it.
        }

        return null;
    }

    // ── ListObjects ───────────────────────────────────────────────

    public async IAsyncEnumerable<StorageObjectInfo> ListObjects(
        ContainerName container,
        string? prefix = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        // Populate manifest from durable on first call if empty
        if (!_manifestPopulated && _durableList is { } durableList)
        {
            await PopulateManifestFromDurable(durableList, _durable.Names.Container(container.Logical), ct);
            _manifestPopulated = true;
        }

        var entries = _manifest.All();
        foreach (var entry in entries)
        {
            if (prefix is not null && !entry.Key.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            yield return new StorageObjectInfo(
                Key: entry.Key,
                Size: entry.Size,
                LastModified: entry.LastAccess,
                ETag: entry.ETag);
        }
    }

    // ── Background sync ───────────────────────────────────────────

    private async Task BackgroundSyncLoop(CancellationToken ct)
    {
        // Small initial delay to let initialization complete
        try { await Task.Delay(TimeSpan.FromMilliseconds(500), ct); }
        catch (OperationCanceledException) { return; }

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await DrainAndSync(ct);
                await RunEvictionIfNeeded(ct);
                await PersistManifest(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Replicated: sync cycle failed, will retry next interval");
            }

            try { await Task.Delay(SyncInterval, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task DrainAndSync(CancellationToken ct)
    {
        var entries = _journal.Drain();
        if (entries.Count == 0)
            return;

        _logger.LogDebug("Replicated: draining {Count} journal entries", entries.Count);

        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                switch (entry.Op)
                {
                    case SyncOperationType.Put:
                        await SyncPut(entry, ct);
                        break;

                    case SyncOperationType.Delete:
                        await SyncDelete(entry, ct);
                        break;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Re-queue remaining on shutdown
                RequeueEntries(entries, entries.ToList().IndexOf(entry));
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Replicated: sync failed for {Op} {Key}, will retry", entry.Op, entry.Key);
                // Re-queue this entry for next cycle
                _journal.Append(entry, _journalPath);
            }
        }

        // Truncate journal file after successful drain
        SyncJournal.Truncate(_journalPath);
    }

    private async Task SyncPut(SyncJournalEntry entry, CancellationToken ct)
    {
        // Read from cache
        Stream cacheStream;
        try
        {
            cacheStream = await _cache.OpenRead(_cache.Names.Container(entry.Container), _cache.Names.Key(entry.Key), ct);
        }
        catch (Exception ex) when (Missing(_cache, ex))
        {
            _logger.LogWarning("Replicated: cache miss during sync for {Key} — file may have been evicted or deleted", entry.Key);
            return;
        }

        await using (cacheStream)
        {
            await _durable.Write(_durable.Names.Container(entry.Container), _durable.Names.Key(entry.Key), cacheStream, null, ct);
        }

        // Mark synced in manifest
        var manifest = _manifest.Get(entry.Key);
        if (manifest is not null)
            _manifest.Set(manifest with { Synced = true });

        _logger.LogDebug("Replicated: pushed {Key} to durable", entry.Key);
    }

    private async Task SyncDelete(SyncJournalEntry entry, CancellationToken ct)
    {
        try
        {
            await _durable.Delete(_durable.Names.Container(entry.Container), _durable.Names.Key(entry.Key), ct);
        }
        catch (Exception ex) when (Missing(_durable, ex))
        {
            // Already gone from durable — acceptable
        }

        _logger.LogDebug("Replicated: deleted {Key} from durable", entry.Key);
    }

    // ── Eviction ──────────────────────────────────────────────────

    private async Task RunEvictionIfNeeded(CancellationToken ct)
    {
        if (string.Equals(_cacheOptions.Policy, "pinned", StringComparison.OrdinalIgnoreCase))
            return;

        var maxBytes = _cacheOptions.ParseMaxSizeBytes();
        if (maxBytes is null or <= 0)
            return; // Unlimited cache — no eviction

        var currentSize = _manifest.CachedSize();
        var highThreshold = (long)(maxBytes.Value * _cacheOptions.HighWatermark / 100.0);
        var lowThreshold = (long)(maxBytes.Value * _cacheOptions.LowWatermark / 100.0);

        if (currentSize <= highThreshold)
            return;

        _logger.LogInformation(
            "Replicated: cache size {Current} exceeds high watermark {High}, evicting to {Low}",
            currentSize, highThreshold, lowThreshold);

        // Get candidates: synced=true, sorted by lastAccess ascending
        var candidates = _manifest.EvictionCandidates(count: int.MaxValue);

        foreach (var candidate in candidates)
        {
            if (currentSize <= lowThreshold)
                break;

            ct.ThrowIfCancellationRequested();

            try
            {
                await _cache.Delete(_cache.Names.Container(_container), _cache.Names.Key(candidate.Key), ct);
            }
            catch (Exception ex) when (Missing(_cache, ex))
            {
                // Already gone
            }

            currentSize -= candidate.Size;
            _manifest.Set(candidate with { Cached = false });

            _logger.LogDebug("Replicated: evicted {Key} ({Size} bytes)", candidate.Key, candidate.Size);
        }
    }

    // ── Initialization ────────────────────────────────────────────

    private async Task Initialize()
    {
        try
        {
            await _manifest.Load(_manifestPath);
            await _journal.Load(_journalPath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Replicated: failed to load persisted state, starting fresh");
        }
    }

    private async Task PopulateManifestFromDurable(IListOperations durableList, ContainerName container, CancellationToken ct)
    {
        try
        {
            await foreach (var obj in durableList.ListObjects(container, prefix: null, ct))
            {
                var existing = _manifest.Get(obj.Key);
                if (existing is null)
                {
                    _manifest.Set(new ManifestEntry
                    {
                        Key = obj.Key,
                        Size = obj.Size,
                        ETag = obj.ETag,
                        Cached = false,
                        Synced = true,
                        LastAccess = obj.LastModified
                    });
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Replicated: failed to populate manifest from durable, will retry later");
        }
    }

    private async Task PersistManifest(CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            await _manifest.Save(_manifestPath, ct);
        }
        catch (OperationCanceledException)
        {
            // Don't log on shutdown
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Replicated: failed to persist manifest");
        }
    }

    // ── Pull-through helper ───────────────────────────────────────

    private async Task<Stream> PullThrough(ContainerName container, ObjectKey key, Stream durableStream, CancellationToken ct)
    {
        // Buffer once, bounded (memory, then a temporary file), write to cache, return a seekable stream
        BufferedBlob buffered;
        await using (durableStream)
        {
            buffered = await BlobStreams.Buffer(durableStream, ct);
        }

        var ms = buffered.Content;
        long size = buffered.Length;

        // Write to cache
        try
        {
            await _cache.Write(container, key, ms, null, ct);
        }
        catch
        {
            await ms.DisposeAsync();
            throw;
        }

        // Update manifest
        _manifest.Set(new ManifestEntry
        {
            Key = key.Value,
            Size = size,
            Cached = true,
            Synced = true,
            LastAccess = DateTimeOffset.UtcNow
        });

        // Return a fresh stream from cache
        try
        {
            var cached = await _cache.OpenRead(container, key, ct);
            await ms.DisposeAsync();
            return cached;
        }
        catch (Exception ex)
        {
            // Re-open of the just-written cache entry failed; return the buffered copy so
            // the caller still gets the data. Kept broad on purpose; logged so a cache that
            // fails immediately after Write is diagnosable.
            _logger.LogDebug(ex, "Replicated: re-open after pull-through Write failed for {Key}, returning buffered copy", key);
            ms.Position = 0;
            return ms;
        }
    }

    // ── Manifest helpers ──────────────────────────────────────────

    private void UpdateManifestFromStat(string key, ObjectStat stat, bool cached)
    {
        var existing = _manifest.Get(key);
        _manifest.Set(new ManifestEntry
        {
            Key = key,
            Size = stat.Length ?? existing?.Size ?? 0,
            ETag = stat.ETag ?? existing?.ETag,
            Cached = cached || (existing?.Cached ?? false),
            Synced = !cached || (existing?.Synced ?? false),
            LastAccess = DateTimeOffset.UtcNow
        });
    }

    private void RequeueEntries(IReadOnlyList<SyncJournalEntry> entries, int fromIndex)
    {
        for (int i = fromIndex; i < entries.Count; i++)
        {
            _journal.Append(entries[i], _journalPath);
        }
    }

    // ── Tier names and failures ───────────────────────────────────

    // Each tier names the object through its own grammar, both before either tier is called.
    private ((ContainerName Container, ObjectKey Key) Cache, (ContainerName Container, ObjectKey Key) Durable) Tiers(
        ContainerName container,
        ObjectKey key)
        => ((_cache.Names.Container(container.Logical), _cache.Names.Key(key.Value)),
            (_durable.Names.Container(container.Logical), _durable.Names.Key(key.Value)));

    // A tier's absence, classified through its own failure map, never by message text.
    private static bool Missing(IBlobStore tier, Exception failure)
        => failure is AdapterFailureException { Kind: AdapterFailureKind.NotFound }
           || (failure is not OperationCanceledException
               && tier.Failures.Classify(failure, out _).Kind == AdapterFailureKind.NotFound);

    private IRangedRead CacheRange() => _cacheRange ?? throw NoRange(_cache);

    // Every store Koan ships reads ranges natively, so each tier normally has one.
    private static NotSupportedException NoRange(IBlobStore tier)
        => new($"The replicated tier '{tier.Name}' does not read byte ranges; reference a store that does for this tier.");

    // ── Dispose ───────────────────────────────────────────────────

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _cts.Cancel();

        try
        {
            // Give the sync task a brief window to finish its current cycle
            _syncTask.Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException)
        {
            // Expected on cancellation
        }

        // Final persist (best-effort: Dispose must never throw)
        try { _manifest.Save(_manifestPath).GetAwaiter().GetResult(); }
        catch (Exception ex)
        {
            // Kept broad on purpose — Dispose must not throw — but logged so a lost final
            // manifest persist on shutdown is diagnosable.
            _logger.LogDebug(ex, "Replicated: final manifest persist on dispose failed (best-effort)");
        }

        _cts.Dispose();

        if (_cache is IDisposable cacheDisposable)
            cacheDisposable.Dispose();
        if (_durable is IDisposable durableDisposable)
            durableDisposable.Dispose();
    }
}
