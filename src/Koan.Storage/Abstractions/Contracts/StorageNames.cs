using System.Text;
using Koan.Core.Naming;

namespace Koan.Storage.Abstractions;

/// <summary>
/// How a store names its objects and containers, declared as data (ARCH-0151, storage layer 3 and tools T2, T3). The
/// rules every store shares are fixed in <see cref="Key"/> and <see cref="Container"/>; a store adds only what it
/// refuses beyond them. The layer builds every <see cref="ObjectKey"/> and <see cref="ContainerName"/> through the
/// elected store's names, so a name the store would refuse is refused before the store sees it.
/// </summary>
public sealed record StorageNames
{
    /// <summary>The names a store declares when it adds nothing to the shared rules.</summary>
    public static StorageNames Default { get; } = new();

    /// <summary>The store's rules for an object key, beyond the shared grammar. Keys are lower case unless a store
    /// declares otherwise (owner decision, 2026-12-03); a store that adds rules starts from these
    /// (<c>Default.Keys with { ... }</c>).</summary>
    public StorageNameRules Keys { get; init; } = new() { MaxBytes = 1024, Casing = StorageNameCasing.Lower };

    /// <summary>The store's rules for a container name.</summary>
    public StorageNameRules Containers { get; init; } = new() { MaxBytes = 255, Forbidden = "/\\" };

    /// <summary>
    /// The particle placed before every container name, joined by <c>-</c>, when the store's container names are shared
    /// beyond this application (an S3 bucket name is global); null when they are not.
    /// </summary>
    public string? Namespace { get; init; }

    /// <summary>
    /// Builds an object key: the store's casing applied (invariant culture); <c>/</c> separates segments; no leading
    /// <c>/</c>; no empty, <c>.</c> or <c>..</c> segment; no control character; then the store's <see cref="Keys"/>.
    /// The key as given is kept on it (<see cref="ObjectKey.Given"/>) for a store with a place to record it.
    /// </summary>
    /// <exception cref="ArgumentException">The key breaks a rule; the message names it.</exception>
    public ObjectKey Key(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var given = key;
        key = Cased(key);
        if (key.Length == 0) throw Refused(key, "is empty");
        if (key[0] == '/') throw Refused(key, "starts with '/'");

        foreach (var segment in key.Split('/'))
        {
            if (segment.Length == 0) throw Refused(key, "has an empty segment");
            if (segment is "." or "..") throw Refused(key, $"has a '{segment}' segment");
        }

        Keys.Check(key, "object key");
        return new ObjectKey(key, given);

        static ArgumentException Refused(string key, string why)
            => new($"The object key '{key}' {why}. Keys are '/'-separated segments, none empty, '.' or '..'.", nameof(key));
    }

    /// <summary>A listing prefix in the store's key casing, so it matches keys as this store's names build them. A
    /// prefix is not a key (it may end in <c>/</c>), so no other rule applies.</summary>
    public string? Prefix(string? prefix) => string.IsNullOrEmpty(prefix) ? prefix : Cased(prefix);

    private string Cased(string key) => Keys.Casing == StorageNameCasing.Lower ? key.ToLowerInvariant() : key;

    /// <summary>
    /// Builds the store's name for a container: the <see cref="Namespace"/> particle first when there is one (composed
    /// by <see cref="IdentifierComposer"/> within <see cref="StorageNameRules.MaxBytes"/>), the store's casing applied,
    /// then the store's <see cref="Containers"/> rules.
    /// </summary>
    /// <exception cref="ArgumentException">The container name breaks a rule; the message names it.</exception>
    public ContainerName Container(string container)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(container);
        var composed = string.IsNullOrWhiteSpace(Namespace)
            ? container
            : IdentifierComposer.Compose(
                container,
                [new Particle(0, "namespace", Namespace, ParticlePosition.Leading, "-")],
                new CompositionPolicy("-", VerbatimParticleFormatter.Instance, Containers.MaxBytes));
        if (Containers.Casing == StorageNameCasing.Lower) composed = composed.ToLowerInvariant();
        Containers.Check(composed, "container name");
        return new ContainerName(container, composed);
    }
}

/// <summary>One kind of name's rules beyond the shared grammar. The member names follow core's name grammar, which
/// this folds into once it exists (storage lane RS2).</summary>
public sealed record StorageNameRules
{
    /// <summary>The fewest UTF-8 bytes a name may have.</summary>
    public int MinBytes { get; init; } = 1;

    /// <summary>The most UTF-8 bytes a name may have.</summary>
    public int MaxBytes { get; init; } = 1024;

    /// <summary>The casing the store gives a name.</summary>
    public StorageNameCasing Casing { get; init; }

    /// <summary>Characters the store refuses.</summary>
    public string Forbidden { get; init; } = "";

    /// <summary>When set, the only characters the store accepts.</summary>
    public string? Only { get; init; }

    /// <summary>Endings the store refuses on any <c>/</c>-separated segment of a name, compared ordinally after its
    /// casing (Local refuses <c>.koan.json</c>, the ending of its own records).</summary>
    public IReadOnlyList<string> ForbiddenEndings { get; init; } = [];

    internal void Check(string name, string what)
    {
        var bytes = Encoding.UTF8.GetByteCount(name);
        if (bytes < MinBytes || bytes > MaxBytes)
            throw new ArgumentException($"The {what} '{name}' is {bytes} bytes; this store takes {MinBytes} to {MaxBytes}.", nameof(name));

        foreach (var c in name)
        {
            if (char.IsControl(c) || Forbidden.Contains(c) || (Only is not null && !Only.Contains(c)))
                throw new ArgumentException($"The {what} '{name}' has a character this store refuses ('{Printable(c)}').", nameof(name));
        }

        if (ForbiddenEndings.Count == 0) return;
        foreach (var segment in name.Split('/'))
        foreach (var ending in ForbiddenEndings)
        {
            if (segment.EndsWith(ending, StringComparison.Ordinal))
                throw new ArgumentException($"The {what} '{name}' has a segment ending in '{ending}', which this store keeps for itself.", nameof(name));
        }
    }

    private static string Printable(char c) => char.IsControl(c) ? $"\\u{(int)c:x4}" : c.ToString();
}

/// <summary>The casing a store gives a name.</summary>
public enum StorageNameCasing
{
    /// <summary>The name keeps the casing it was given.</summary>
    AsGiven,

    /// <summary>The name is lowercased.</summary>
    Lower
}

/// <summary>An object key the layer built through the store's names. Ordinal, case-sensitive.</summary>
public readonly record struct ObjectKey
{
    internal ObjectKey(string value, string given)
    {
        Value = value;
        Given = given;
    }

    /// <summary>The key's text, in the store's casing: what the store is asked for.</summary>
    public string Value { get; }

    /// <summary>The key as the caller gave it, before the store's casing; metadata, never used for lookup.</summary>
    public string Given { get; }

    /// <inheritdoc />
    public override string ToString() => Value ?? "";
}

/// <summary>A container the layer named through the store's names: the name the application gave and the store's own.</summary>
public readonly record struct ContainerName
{
    internal ContainerName(string logical, string value)
    {
        Logical = logical;
        Value = value;
    }

    /// <summary>The name the application gave.</summary>
    public string Logical { get; }

    /// <summary>The store's name for it (a bucket, a directory).</summary>
    public string Value { get; }

    /// <inheritdoc />
    public override string ToString() => Value ?? "";
}
