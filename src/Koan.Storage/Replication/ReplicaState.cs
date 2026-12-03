using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Koan.Core.Nodes;
using Koan.Core.Routes;

namespace Koan.Storage.Replication;

/// <summary>One object a replicated store knows, by <c>(container, key)</c>: its length, entity tag and content type,
/// whether the cache holds it and the durable tier has it, when it last changed and was last read, and the journal
/// sequence of the write it describes.</summary>
internal sealed record ReplicaEntry(
    string Container,
    string Key,
    long Size,
    string? ETag,
    string? ContentType,
    bool Cached,
    bool Synced,
    DateTimeOffset Changed,
    DateTimeOffset LastAccess,
    long Sequence);

internal enum ReplicaOp { Put, Delete }

/// <summary>A change the durable tier has not taken yet: the latest for its <c>(container, key)</c>.</summary>
internal sealed record ReplicaPending(ReplicaOp Op, string Container, string Key, long Sequence);

[JsonSerializable(typeof(ReplicaEntry))]
[JsonSerializable(typeof(ReplicaPending))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
internal sealed partial class ReplicaJson : JsonSerializerContext;

/// <summary>
/// What a replicated store knows of its objects, by <c>(container, key)</c>, saved whole to one file under the
/// replica's route and committed with <see cref="LocalRoute.Replace(string, string, CancellationToken)"/>.
/// </summary>
internal sealed class ReplicaManifest(string path)
{
    private readonly ConcurrentDictionary<(string Container, string Key), ReplicaEntry> _entries = new();
    private int _dirty;

    public ReplicaEntry? Get(string container, string key) => _entries.GetValueOrDefault((container, key));

    public void Set(ReplicaEntry entry)
    {
        _entries[(entry.Container, entry.Key)] = entry;
        Volatile.Write(ref _dirty, 1);
    }

    public bool Remove(string container, string key)
    {
        var removed = _entries.TryRemove((container, key), out _);
        if (removed) Volatile.Write(ref _dirty, 1);
        return removed;
    }

    /// <summary>A read: the entry's last access moves to <paramref name="now"/>.</summary>
    public void Touch(string container, string key, DateTimeOffset now)
    {
        if (Get(container, key) is { } entry) Set(entry with { LastAccess = now });
    }

    public IReadOnlyList<ReplicaEntry> In(string container)
        => _entries.Values.Where(entry => entry.Container == container).ToArray();

    public long CachedSize() => _entries.Values.Where(static entry => entry.Cached).Sum(static entry => entry.Size);

    /// <summary>Cached objects the durable tier has, least recently read first: what eviction may drop.</summary>
    public IEnumerable<ReplicaEntry> Evictable()
        => _entries.Values.Where(static entry => entry.Synced && entry.Cached).OrderBy(static entry => entry.LastAccess).ToArray();

    public async Task Load(CancellationToken ct)
    {
        foreach (var entry in await ReplicaFile.Read(path, ReplicaJson.Default.ReplicaEntry, ct).ConfigureAwait(false))
            _entries[(entry.Container, entry.Key)] = entry;
    }

    /// <summary>Saves the manifest when it changed since the last save.</summary>
    public Task Save(CancellationToken ct)
        => Interlocked.Exchange(ref _dirty, 0) == 1
            ? ReplicaFile.Write(path, _entries.Values.ToArray(), ReplicaJson.Default.ReplicaEntry, ct)
            : Task.CompletedTask;
}

/// <summary>
/// The changes the durable tier has not taken, one per <c>(container, key)</c>: a later change replaces an earlier one.
/// Each change is appended to the journal file as it happens; once changes are taken, the file is rewritten with what is
/// left and committed whole, under the same gate as an append, so no append is lost to the rewrite. A failed change is
/// retried on <see cref="RetrySchedule"/>; past its limit it waits for a newer change of its object, or for the next
/// start, which retries everything loaded.
/// </summary>
internal sealed class ReplicaJournal(string path, RetrySchedule schedule)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<(string Container, string Key), Slot> _slots = [];
    private long _sequence;

    private sealed class Slot(ReplicaPending pending)
    {
        public ReplicaPending Pending { get; } = pending;
        public int Attempts { get; set; }
        public DateTimeOffset Due { get; set; } = DateTimeOffset.MinValue;
        public bool GaveUp { get; set; }
    }

    /// <summary>Changes that failed at least once and are still retried, and those past the schedule's limit.</summary>
    public (int Retrying, int GaveUp) Behind
    {
        get
        {
            _gate.Wait();
            try
            {
                return (_slots.Values.Count(static slot => slot.Attempts > 0 && !slot.GaveUp),
                        _slots.Values.Count(static slot => slot.GaveUp));
            }
            finally { _gate.Release(); }
        }
    }

    public async Task<long> Append(ReplicaOp op, string container, string key, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var pending = new ReplicaPending(op, container, key, ++_sequence);
            _slots[(container, key)] = new Slot(pending);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.AppendAllTextAsync(
                path,
                JsonSerializer.Serialize(pending, ReplicaJson.Default.ReplicaPending) + "\n",
                ct).ConfigureAwait(false);
            return pending.Sequence;
        }
        finally { _gate.Release(); }
    }

    public IReadOnlyList<ReplicaPending> Due(DateTimeOffset now)
    {
        _gate.Wait();
        try
        {
            return _slots.Values.Where(slot => !slot.GaveUp && slot.Due <= now)
                .Select(static slot => slot.Pending).OrderBy(static pending => pending.Sequence).ToArray();
        }
        finally { _gate.Release(); }
    }

    /// <summary>The durable tier took <paramref name="pending"/>; a newer change of the same object stays.</summary>
    public void Taken(ReplicaPending pending)
    {
        _gate.Wait();
        try
        {
            if (_slots.TryGetValue((pending.Container, pending.Key), out var slot) && slot.Pending.Sequence == pending.Sequence)
                _slots.Remove((pending.Container, pending.Key));
        }
        finally { _gate.Release(); }
    }

    public void Failed(ReplicaPending pending, DateTimeOffset now)
    {
        _gate.Wait();
        try
        {
            if (!_slots.TryGetValue((pending.Container, pending.Key), out var slot) || slot.Pending.Sequence != pending.Sequence)
                return;
            slot.Attempts++;
            if (schedule.Delay(slot.Attempts) is { } delay) slot.Due = now + delay;
            else slot.GaveUp = true;
        }
        finally { _gate.Release(); }
    }

    public async Task Load(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var pending in await ReplicaFile.Read(path, ReplicaJson.Default.ReplicaPending, ct).ConfigureAwait(false))
            {
                _slots[(pending.Container, pending.Key)] = new Slot(pending);
                _sequence = Math.Max(_sequence, pending.Sequence);
            }
        }
        finally { _gate.Release(); }
    }

    /// <summary>Rewrites the file with the changes left.</summary>
    public async Task Compact(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var left = _slots.Values.Select(static slot => slot.Pending).OrderBy(static pending => pending.Sequence).ToArray();
            await ReplicaFile.Write(path, left, ReplicaJson.Default.ReplicaPending, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }
}

/// <summary>JSON lines read leniently (a torn last line from a crash is skipped) and written whole, from a temporary
/// file beside the target.</summary>
internal static class ReplicaFile
{
    public static async Task<IReadOnlyList<T>> Read<T>(string path, JsonTypeInfo<T> type, CancellationToken ct)
    {
        if (!File.Exists(path)) return [];
        var read = new List<T>();
        foreach (var line in await File.ReadAllLinesAsync(path, ct).ConfigureAwait(false))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (JsonSerializer.Deserialize(line, type) is { } item) read.Add(item);
            }
            catch (JsonException)
            {
            }
        }

        return read;
    }

    public static async Task Write<T>(string path, IReadOnlyList<T> items, JsonTypeInfo<T> type, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.CreateVersion7():N}.tmp";
        var text = new StringBuilder();
        foreach (var item in items) text.Append(JsonSerializer.Serialize(item, type)).Append('\n');
        await File.WriteAllTextAsync(temp, text.ToString(), ct).ConfigureAwait(false);
        await LocalRoute.Replace(temp, path, ct).ConfigureAwait(false);
    }
}
