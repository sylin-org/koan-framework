using System.Numerics;

namespace Koan.Data.Core.Facets;

/// <summary>
/// Controls how multiple positive selections within the same facet group combine.
/// </summary>
public enum FacetSelectionMode
{
    /// <summary>Matches items carrying at least one selected token in the group (disjunctive multi-select).</summary>
    OrWithinGroup = 0,

    /// <summary>Matches items carrying every selected token in the group (conjunctive refinement).</summary>
    AndWithinGroup = 1
}

/// <summary>
/// Factory entry point for building <see cref="BitsetFacetIndex{TItem}"/> instances.
/// </summary>
public static class BitsetFacetIndex
{
    /// <summary>
    /// Builds an immutable bitset facet index over <paramref name="items"/> using the dimensions declared in <paramref name="configure"/>.
    /// </summary>
    public static BitsetFacetIndex<TItem> Build<TItem>(
        IReadOnlyList<TItem> items,
        Action<BitsetFacetIndexBuilder<TItem>> configure)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(configure);

        var builder = new BitsetFacetIndexBuilder<TItem>(items);
        configure(builder);
        return builder.Build();
    }
}

/// <summary>
/// Fluent builder for declaring single-value facets, multi-value facets (with optional hierarchical dot rollups),
/// and predicate buckets on a <see cref="BitsetFacetIndex{TItem}"/>.
/// </summary>
public sealed class BitsetFacetIndexBuilder<TItem>
{
    private readonly IReadOnlyList<TItem> _items;
    private readonly int _wordCount;
    private readonly List<string> _groupOrder = [];
    private readonly Dictionary<string, Dictionary<string, ulong[]>> _groups = new(StringComparer.Ordinal);

    internal BitsetFacetIndexBuilder(IReadOnlyList<TItem> items)
    {
        _items = items;
        _wordCount = (items.Count + 63) >> 6;
    }

    /// <summary>Indexes a single optional token per item into <paramref name="group"/>.</summary>
    public BitsetFacetIndexBuilder<TItem> Facet(string group, Func<TItem, string?> selector)
    {
        ArgumentException.ThrowIfNullOrEmpty(group);
        ArgumentNullException.ThrowIfNull(selector);

        var tokens = EnsureGroup(group);
        for (var i = 0; i < _items.Count; i++)
        {
            var value = selector(_items[i]);
            if (string.IsNullOrEmpty(value)) continue;
            SetBit(tokens, value, i);
        }

        return this;
    }

    /// <summary>
    /// Indexes zero or more tokens per item into <paramref name="group"/>. When <paramref name="hierarchicalDotRollups"/>
    /// is <see langword="true"/>, a dotted token such as <c>"area.audio.tts"</c> also indexes <c>"area"</c> and
    /// <c>"area.audio"</c> in the same group.
    /// </summary>
    public BitsetFacetIndexBuilder<TItem> FacetMany(
        string group,
        Func<TItem, IEnumerable<string>> selector,
        bool hierarchicalDotRollups = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(group);
        ArgumentNullException.ThrowIfNull(selector);

        var tokens = EnsureGroup(group);
        for (var i = 0; i < _items.Count; i++)
        {
            var values = selector(_items[i]);
            if (values is null) continue;

            foreach (var raw in values)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                if (hierarchicalDotRollups)
                {
                    var dot = 0;
                    while ((dot = raw.IndexOf('.', dot)) >= 0)
                    {
                        if (dot > 0) SetBit(tokens, raw[..dot], i);
                        dot++;
                    }
                }
                SetBit(tokens, raw, i);
            }
        }

        return this;
    }

    /// <summary>Indexes items satisfying <paramref name="predicate"/> under <paramref name="bucketKey"/> in <paramref name="group"/>.</summary>
    public BitsetFacetIndexBuilder<TItem> Bucket(string group, string bucketKey, Func<TItem, bool> predicate)
    {
        ArgumentException.ThrowIfNullOrEmpty(group);
        ArgumentException.ThrowIfNullOrEmpty(bucketKey);
        ArgumentNullException.ThrowIfNull(predicate);

        var tokens = EnsureGroup(group);
        var bits = EnsureToken(tokens, bucketKey);
        for (var i = 0; i < _items.Count; i++)
        {
            if (predicate(_items[i]))
                bits[i >> 6] |= 1UL << (i & 63);
        }

        return this;
    }

    internal BitsetFacetIndex<TItem> Build()
    {
        var frozen = new Dictionary<string, IReadOnlyDictionary<string, ulong[]>>(_groups.Count, StringComparer.Ordinal);
        long bytes = 0;
        foreach (var (group, tokens) in _groups)
        {
            var map = new Dictionary<string, ulong[]>(tokens.Count, StringComparer.Ordinal);
            foreach (var (token, words) in tokens)
            {
                map[token] = words;
                bytes += (long)words.Length * sizeof(ulong);
            }
            frozen[group] = map;
        }

        return new BitsetFacetIndex<TItem>(_items, _wordCount, _groupOrder.AsReadOnly(), frozen, bytes);
    }

    private Dictionary<string, ulong[]> EnsureGroup(string group)
    {
        if (!_groups.TryGetValue(group, out var tokens))
        {
            tokens = new Dictionary<string, ulong[]>(StringComparer.Ordinal);
            _groups[group] = tokens;
            _groupOrder.Add(group);
        }
        return tokens;
    }

    private ulong[] EnsureToken(Dictionary<string, ulong[]> tokens, string key)
    {
        if (!tokens.TryGetValue(key, out var words))
        {
            words = _wordCount == 0 ? [] : new ulong[_wordCount];
            tokens[key] = words;
        }
        return words;
    }

    private void SetBit(Dictionary<string, ulong[]> tokens, string key, int index)
    {
        var words = EnsureToken(tokens, key);
        words[index >> 6] |= 1UL << (index & 63);
    }
}

/// <summary>
/// Declarative facet query describing per-group positive selections, excluded <c>!token</c> negations,
/// and per-group combination modes.
/// </summary>
public class BitsetFacetQuery
{
    /// <summary>Per-group selected tokens. Tokens prefixed with <c>!</c> are treated as exclusions.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? Selections { get; init; }

    /// <summary>Per-group excluded tokens (in addition to any <c>!token</c> entries in <see cref="Selections"/>).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? Exclusions { get; init; }

    /// <summary>Optional per-group override controlling OR vs AND combination within a group.</summary>
    public IReadOnlyDictionary<string, FacetSelectionMode>? GroupModes { get; init; }

    /// <summary>Default combination mode when a group is not listed in <see cref="GroupModes"/>.</summary>
    public FacetSelectionMode DefaultMode { get; init; } = FacetSelectionMode.OrWithinGroup;
}

/// <summary>
/// Typed facet query adding an optional item-level <see cref="TextPredicate"/> filter.
/// </summary>
public sealed class BitsetFacetQuery<TItem> : BitsetFacetQuery
{
    /// <summary>Optional predicate receiving <c>(item, index)</c> applied alongside facet filters.</summary>
    public Func<TItem, int, bool>? TextPredicate { get; init; }
}

/// <summary>
/// Evaluation output containing matched items/indices, bitset footprint, and leave-one-out disjunctive counts per group.
/// </summary>
public sealed class BitsetFacetResult<TItem>
{
    internal BitsetFacetResult(
        int totalMatched,
        IReadOnlyList<TItem> matchedItems,
        IReadOnlyList<int> matchedIndices,
        long byteFootprint,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> disjunctiveCounts)
    {
        TotalMatched = totalMatched;
        MatchedItems = matchedItems;
        MatchedIndices = matchedIndices;
        ByteFootprint = byteFootprint;
        DisjunctiveCounts = disjunctiveCounts;
    }

    public int TotalMatched { get; }
    public IReadOnlyList<TItem> MatchedItems { get; }
    public IReadOnlyList<int> MatchedIndices { get; }
    public long ByteFootprint { get; }
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> DisjunctiveCounts { get; }
}

/// <summary>
/// High-speed in-memory bitset facet engine supporting hierarchical rollups, buckets, exclusions,
/// and exact leave-one-out disjunctive counts using hardware bit operations.
/// </summary>
public sealed class BitsetFacetIndex<TItem>
{
    private readonly IReadOnlyList<TItem> _items;
    private readonly int _wordCount;
    private readonly IReadOnlyList<string> _groupOrder;
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, ulong[]>> _groups;

    internal BitsetFacetIndex(
        IReadOnlyList<TItem> items,
        int wordCount,
        IReadOnlyList<string> groupOrder,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, ulong[]>> groups,
        long byteFootprint)
    {
        _items = items;
        _wordCount = wordCount;
        _groupOrder = groupOrder;
        _groups = groups;
        ByteFootprint = byteFootprint;
    }

    public int Count => _items.Count;
    public long ByteFootprint { get; }
    public IReadOnlyList<string> Groups => _groupOrder;

    /// <summary>Evaluates an unconstrained query returning all items and baseline facet counts.</summary>
    public BitsetFacetResult<TItem> Evaluate() => EvaluateCore(null, null, null);

    /// <summary>Evaluates a typed facet query including any <see cref="BitsetFacetQuery{TItem}.TextPredicate"/>.</summary>
    public BitsetFacetResult<TItem> Evaluate(BitsetFacetQuery<TItem> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return EvaluateCore(query, query.TextPredicate, null);
    }

    /// <summary>Evaluates a facet query with an optional <paramref name="textPredicate"/>.</summary>
    public BitsetFacetResult<TItem> Evaluate(BitsetFacetQuery query, Func<TItem, int, bool>? textPredicate = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        return EvaluateCore(query, textPredicate, null);
    }

    internal BitsetFacetResult<TItem> EvaluateCore(
        BitsetFacetQuery? query,
        Func<TItem, int, bool>? textPredicate,
        IReadOnlyDictionary<string, ulong[]>? extraGroupMasks)
    {
        if (_items.Count == 0)
            return EmptyResult();

        var includes = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var exclusions = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var hasImpossibleSelection = false;

        if (query?.Selections is not null)
        {
            foreach (var (group, tokens) in query.Selections)
            {
                if (tokens is null) continue;
                foreach (var token in tokens)
                {
                    if (string.IsNullOrEmpty(token)) continue;
                    if (token.Length > 1 && token[0] == '!')
                    {
                        AddToken(exclusions, group, token[1..]);
                    }
                    else
                    {
                        if (!_groups.ContainsKey(group))
                            hasImpossibleSelection = true;
                        else
                            AddToken(includes, group, token);
                    }
                }
            }
        }

        if (query?.Exclusions is not null)
        {
            foreach (var (group, tokens) in query.Exclusions)
            {
                if (tokens is null) continue;
                foreach (var token in tokens)
                {
                    if (string.IsNullOrEmpty(token)) continue;
                    var clean = token.Length > 1 && token[0] == '!' ? token[1..] : token;
                    if (!string.IsNullOrEmpty(clean))
                        AddToken(exclusions, group, clean);
                }
            }
        }

        var baseMask = new ulong[_wordCount];
        InitFullMask(baseMask);

        foreach (var (group, excludedTokens) in exclusions)
        {
            if (!_groups.TryGetValue(group, out var tokenMap)) continue;
            foreach (var token in excludedTokens)
            {
                if (tokenMap.TryGetValue(token, out var bits))
                    AndNot(baseMask, bits);
            }
        }

        if (textPredicate is not null)
        {
            for (var w = 0; w < _wordCount; w++)
            {
                var word = baseMask[w];
                var baseIdx = w << 6;
                while (word != 0)
                {
                    var bit = BitOperations.TrailingZeroCount(word);
                    var idx = baseIdx + bit;
                    if (!textPredicate(_items[idx], idx))
                        baseMask[w] &= ~(1UL << bit);
                    word &= word - 1;
                }
            }
        }

        var activeGroupMasks = new Dictionary<string, ulong[]>(StringComparer.Ordinal);
        foreach (var group in _groupOrder)
        {
            ulong[]? mask = null;
            if (includes.TryGetValue(group, out var posTokens) && posTokens.Count > 0)
            {
                mask = BuildPositiveMask(group, posTokens, query);
            }

            if (extraGroupMasks is not null && extraGroupMasks.TryGetValue(group, out var extra))
            {
                if (mask is null)
                {
                    mask = (ulong[])extra.Clone();
                }
                else
                {
                    And(mask, extra);
                }
            }

            if (mask is not null)
                activeGroupMasks[group] = mask;
        }

        var matched = new ulong[_wordCount];
        if (!hasImpossibleSelection)
        {
            Array.Copy(baseMask, matched, _wordCount);
            foreach (var mask in activeGroupMasks.Values)
                And(matched, mask);
        }

        var totalMatched = PopCount(matched);
        var matchedIndices = ExtractIndices(matched, totalMatched);
        var matchedItems = new TItem[totalMatched];
        for (var i = 0; i < totalMatched; i++)
            matchedItems[i] = _items[matchedIndices[i]];

        var counts = ComputeDisjunctiveCounts(hasImpossibleSelection, baseMask, matched, activeGroupMasks);
        return new BitsetFacetResult<TItem>(totalMatched, matchedItems, matchedIndices, ByteFootprint, counts);
    }

    private BitsetFacetResult<TItem> EmptyResult()
    {
        var counts = new Dictionary<string, IReadOnlyDictionary<string, int>>(_groupOrder.Count, StringComparer.Ordinal);
        foreach (var group in _groupOrder)
        {
            var groupTokens = _groups[group];
            var map = new Dictionary<string, int>(groupTokens.Count, StringComparer.Ordinal);
            foreach (var token in groupTokens.Keys)
                map[token] = 0;
            counts[group] = map;
        }
        return new BitsetFacetResult<TItem>(0, [], [], ByteFootprint, counts);
    }

    private ulong[] BuildPositiveMask(string group, List<string> tokens, BitsetFacetQuery? query)
    {
        var tokenMap = _groups[group];
        var mode = query?.GroupModes is not null && query.GroupModes.TryGetValue(group, out var gm)
            ? gm
            : query?.DefaultMode ?? FacetSelectionMode.OrWithinGroup;

        var result = new ulong[_wordCount];
        if (mode == FacetSelectionMode.OrWithinGroup)
        {
            foreach (var token in tokens)
            {
                if (tokenMap.TryGetValue(token, out var bits))
                    Or(result, bits);
            }
        }
        else
        {
            InitFullMask(result);
            foreach (var token in tokens)
            {
                if (tokenMap.TryGetValue(token, out var bits))
                {
                    And(result, bits);
                }
                else
                {
                    Array.Clear(result);
                    break;
                }
            }
        }
        return result;
    }

    private Dictionary<string, IReadOnlyDictionary<string, int>> ComputeDisjunctiveCounts(
        bool hasImpossibleSelection,
        ulong[] baseMask,
        ulong[] matched,
        Dictionary<string, ulong[]> activeGroupMasks)
    {
        var counts = new Dictionary<string, IReadOnlyDictionary<string, int>>(_groupOrder.Count, StringComparer.Ordinal);
        var scratch = new ulong[_wordCount];

        foreach (var group in _groupOrder)
        {
            var tokenMap = _groups[group];
            var groupCounts = new Dictionary<string, int>(tokenMap.Count, StringComparer.Ordinal);
            if (hasImpossibleSelection)
            {
                foreach (var token in tokenMap.Keys)
                    groupCounts[token] = 0;
                counts[group] = groupCounts;
                continue;
            }

            ulong[] targetMask;
            if (!activeGroupMasks.ContainsKey(group))
            {
                targetMask = matched;
            }
            else
            {
                Array.Copy(baseMask, scratch, _wordCount);
                foreach (var (otherGroup, otherMask) in activeGroupMasks)
                {
                    if (!string.Equals(otherGroup, group, StringComparison.Ordinal))
                        And(scratch, otherMask);
                }
                targetMask = scratch;
            }

            foreach (var (token, tokenBits) in tokenMap)
                groupCounts[token] = PopCountAnd(targetMask, tokenBits);

            counts[group] = groupCounts;
        }

        return counts;
    }

    private void InitFullMask(ulong[] mask)
    {
        if (_wordCount == 0) return;
        Array.Fill(mask, ulong.MaxValue);
        var rem = _items.Count & 63;
        if (rem != 0)
            mask[^1] = (1UL << rem) - 1UL;
    }

    private int[] ExtractIndices(ulong[] matched, int totalMatched)
    {
        if (totalMatched == 0) return [];
        var indices = new int[totalMatched];
        var pos = 0;
        for (var w = 0; w < _wordCount; w++)
        {
            var word = matched[w];
            var baseIdx = w << 6;
            while (word != 0)
            {
                var bit = BitOperations.TrailingZeroCount(word);
                indices[pos++] = baseIdx + bit;
                word &= word - 1;
            }
        }
        return indices;
    }

    private static void AddToken(Dictionary<string, List<string>> map, string group, string token)
    {
        if (!map.TryGetValue(group, out var list))
        {
            list = [];
            map[group] = list;
        }
        list.Add(token);
    }

    private static void Or(ulong[] target, ulong[] other)
    {
        for (var i = 0; i < target.Length; i++)
            target[i] |= other[i];
    }

    private static void And(ulong[] target, ulong[] other)
    {
        for (var i = 0; i < target.Length; i++)
            target[i] &= other[i];
    }

    private static void AndNot(ulong[] target, ulong[] other)
    {
        for (var i = 0; i < target.Length; i++)
            target[i] &= ~other[i];
    }

    private static int PopCount(ulong[] bits)
    {
        var total = 0;
        for (var i = 0; i < bits.Length; i++)
            total += BitOperations.PopCount(bits[i]);
        return total;
    }

    private static int PopCountAnd(ulong[] a, ulong[] b)
    {
        var total = 0;
        for (var i = 0; i < a.Length; i++)
            total += BitOperations.PopCount(a[i] & b[i]);
        return total;
    }
}
