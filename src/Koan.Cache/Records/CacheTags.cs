using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;

namespace Koan.Cache.Records;

/// <summary>
/// The one tag rule (cache layer 5, T3): trimmed, blanks dropped, lower-cased invariantly, distinct. It applies to the
/// application's tags before scope qualification, so the scope particles a tag gains afterwards keep their case.
/// Stores compare tags ordinally.
/// </summary>
internal static class CacheTags
{
    public static string[] Normalize(IEnumerable<string>? tags)
    {
        if (tags is null) return [];
        var set = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<string>();
        foreach (var tag in tags)
        {
            if (string.IsNullOrWhiteSpace(tag)) continue;
            var normalized = tag.Trim().ToLowerInvariant();
            if (set.Add(normalized)) ordered.Add(normalized);
        }

        return ordered.Count == 0 ? [] : ordered.ToArray();
    }
}

/// <summary>
/// The layer's tag index for a store that has none of its own (cache layer 5, T3): in this process, bounded by the
/// number of tags it holds. Exact for a local store; for a remote store it knows only the keys this node wrote.
/// </summary>
internal sealed class LocalTagIndex(int capacity) : ITagIndex
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _keys = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string[]> _tagsOf = new(StringComparer.Ordinal);

    public ValueTask Index(CacheKeyName key, IReadOnlyCollection<CacheKeyName> tags, CacheDeadline? removeAt, CancellationToken ct)
    {
        var listed = new List<string>(tags.Count);
        foreach (var tag in tags)
        {
            if (!_keys.ContainsKey(tag.Value) && _keys.Count >= capacity) continue;
            _keys.GetOrAdd(tag.Value, static _ => new ConcurrentDictionary<string, byte>(StringComparer.Ordinal))[key.Value] = 0;
            listed.Add(tag.Value);
        }

        _tagsOf[key.Value] = listed.ToArray();
        return ValueTask.CompletedTask;
    }

    public async IAsyncEnumerable<CacheKeyName> Keys(CacheKeyName tag, [EnumeratorCancellation] CancellationToken ct)
    {
        if (!_keys.TryGetValue(tag.Value, out var keys)) yield break;
        foreach (var key in keys.Keys)
        {
            ct.ThrowIfCancellationRequested();
            yield return new CacheKeyName(key);
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    public ValueTask Unindex(CacheKeyName key, IReadOnlyCollection<CacheKeyName> tags, CancellationToken ct)
    {
        foreach (var tag in tags) Drop(tag.Value, key.Value);
        return ValueTask.CompletedTask;
    }

    /// <summary>Removes <paramref name="key"/> from every tag it was listed under.</summary>
    public void Forget(CacheKeyName key)
    {
        if (!_tagsOf.TryRemove(key.Value, out var tags)) return;
        foreach (var tag in tags) Drop(tag, key.Value);
    }

    private void Drop(string tag, string key)
    {
        if (!_keys.TryGetValue(tag, out var keys)) return;
        keys.TryRemove(key, out _);
        if (keys.IsEmpty) _keys.TryRemove(new KeyValuePair<string, ConcurrentDictionary<string, byte>>(tag, keys));
    }
}
