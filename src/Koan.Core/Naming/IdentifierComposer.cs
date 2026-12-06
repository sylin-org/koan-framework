using System.Security.Cryptography;
using System.Text;

namespace Koan.Core.Naming;

/// <summary>
/// ARCH-0096: the single engine that composes a physical or logical identifier from an <b>anchor</b> plus an
/// <b>ordered set of policy-rendered particles</b>. Every pillar that builds an identifier (data storage names,
/// cache keys, ...) delegates here, so a cross-cutting axis (partition, tenant) renders identically wherever it
/// appears — the divergence that one hand-rolled composition per pillar produced. Pure, synchronous,
/// deterministic; allocation-free on the no-particle and all-omitted fast paths.
/// </summary>
public static class IdentifierComposer
{
    /// <summary>
    /// Compose <paramref name="anchor"/> with <paramref name="particles"/> under <paramref name="policy"/>.
    /// Particles apply in a total, stable order (by <see cref="Particle.Order"/>, ties broken by axis); a
    /// particle whose formatted token is null/empty is omitted; the result is clamped to the policy's byte limit.
    /// </summary>
    public static string Compose(string anchor, ReadOnlySpan<Particle> particles, in CompositionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(anchor);

        // Fast path: no particles → the anchor itself, unchanged (byte-parity with a bare base name; 0 alloc).
        if (particles.Length == 0)
            return Clamp(anchor, anchor, policy);

        // Single-particle path (the dominant storage-name case): one concat, or the anchor if the token omits.
        if (particles.Length == 1)
        {
            var p0 = particles[0];
            var only = policy.Formatter.Format(p0.Value);
            if (string.IsNullOrEmpty(only)) return Clamp(anchor, anchor, policy);
            var s0 = p0.Separator ?? policy.Separator;
            if (p0.Position == ParticlePosition.Leading)
            {
                var lead = only + s0 + anchor;          // token{sep}anchor (e.g. 2a6v7.Todo)
                return Clamp(lead, lead, policy);        // nothing trails ⇒ the whole string is the readable head
            }
            var single = anchor + s0 + only;            // anchor{sep}token — byte-identical to the prior path
            return Clamp(single, anchor, policy);
        }

        // Multi-particle: deterministic order via a stackalloc index buffer (no heap), then split by position.
        Span<int> order = particles.Length <= 16 ? stackalloc int[particles.Length] : new int[particles.Length];
        for (var i = 0; i < particles.Length; i++) order[i] = i;
        StableSort(order, particles);

        // Build [leading tokens] anchor [trailing tokens], each joined by its own (or the policy's) separator.
        var leading = new StringBuilder();
        var trailing = new StringBuilder();
        foreach (var oi in order)
        {
            var p = particles[oi];
            var token = policy.Formatter.Format(p.Value);
            if (string.IsNullOrEmpty(token)) continue;
            var sep = p.Separator ?? policy.Separator;
            if (p.Position == ParticlePosition.Leading) leading.Append(token).Append(sep);
            else trailing.Append(sep).Append(token);
        }

        if (leading.Length == 0 && trailing.Length == 0) return Clamp(anchor, anchor, policy);

        // The readable head (preserved on overflow) is the leading particles + anchor, so a leading tenant prefix
        // survives the byte clamp as far as it fits; the hash of the full identifier keeps it unique regardless.
        var head = leading.Length == 0 ? anchor : leading.Append(anchor).ToString();
        var full = trailing.Length == 0 ? head : head + trailing.ToString();
        return Clamp(full, head, policy);
    }

    private static void StableSort(Span<int> order, ReadOnlySpan<Particle> particles)
    {
        // Insertion sort: stable, allocation-free, ideal for the small N (1-4) particle sets in practice.
        for (var i = 1; i < order.Length; i++)
        {
            var cur = order[i];
            var j = i - 1;
            while (j >= 0 && Compare(particles[order[j]], particles[cur]) > 0)
            {
                order[j + 1] = order[j];
                j--;
            }
            order[j + 1] = cur;
        }
    }

    private static int Compare(in Particle a, in Particle b)
    {
        var c = a.Order.CompareTo(b.Order);
        return c != 0 ? c : string.CompareOrdinal(a.Axis, b.Axis);
    }

    /// <summary>Normalizes a single standalone identifier under <paramref name="grammar"/> (R58).</summary>
    public static string Sanitize(string value, NameGrammar grammar, string separator = "_")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        ArgumentNullException.ThrowIfNull(grammar);
        var formatted = grammar.Casing.Apply(value);
        return Compose(formatted, ReadOnlySpan<Particle>.Empty,
            new CompositionPolicy(separator, VerbatimParticleFormatter.Instance, grammar.MaxBytes, grammar.AllowedCharacters));
    }

    // --- length and character policy: the one hash and byte clamp every issued name uses ---

    private static string Clamp(string identifier, string head, in CompositionPolicy policy)
    {
        var allowed = policy.AllowedCharacters;
        var (sanitizedId, idChanged) = SanitizeChars(identifier, allowed);
        var (sanitizedHead, headChanged) = idChanged || !string.Equals(head, identifier, StringComparison.Ordinal)
            ? SanitizeChars(head, allowed)
            : (sanitizedId, false);

        var max = policy.MaxBytes;
        var tooLong = max.HasValue && ByteLength(sanitizedId) > max.Value;
        if (!idChanged && !headChanged && !tooLong)
            return identifier;

        const int hashChars = 8;
        var hash = Hash(identifier, hashChars);
        if (!max.HasValue)
            return sanitizedId + policy.Separator + hash;

        var prefix = TrimToBytes(sanitizedHead, max.Value - hashChars - policy.Separator.Length); // reserve separator + hash
        return prefix + policy.Separator + hash;
    }

    private static (string Value, bool Changed) SanitizeChars(string value, string? allowed)
    {
        if (string.IsNullOrEmpty(allowed) || string.IsNullOrEmpty(value))
            return (value, false);

        for (var i = 0; i < value.Length; i++)
        {
            if (allowed.IndexOf(value[i]) >= 0) continue;

            var sb = new StringBuilder(value, 0, i, value.Length);
            sb.Append('_');
            for (var j = i + 1; j < value.Length; j++)
                sb.Append(allowed.IndexOf(value[j]) >= 0 ? value[j] : '_');
            return (sb.ToString(), true);
        }

        return (value, false);
    }

    private static int ByteLength(string value) => Encoding.UTF8.GetByteCount(value ?? "");

    /// <summary>
    /// The deterministic short hash (lower-case hex, SHA-256 prefix) of <paramref name="value"/>, stable across processes
    /// and runs: the disambiguator of a clamped or namespace-folded name.
    /// </summary>
    public static string Hash(string value, int hexChars = 8)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value ?? ""));
        var byteCount = Math.Clamp((hexChars + 1) / 2, 1, bytes.Length);
        return Convert.ToHexString(bytes, 0, byteCount).ToLowerInvariant()[..hexChars];
    }

    /// <summary><paramref name="value"/> cut so its UTF-8 length is at most <paramref name="maxBytes"/>.</summary>
    public static string TrimToBytes(string value, int maxBytes)
    {
        if (string.IsNullOrEmpty(value) || ByteLength(value) <= maxBytes) return value ?? "";
        var take = Math.Min(value.Length, maxBytes);
        while (take > 0 && ByteLength(value[..take]) > maxBytes) take--;
        return value[..take];
    }
}
