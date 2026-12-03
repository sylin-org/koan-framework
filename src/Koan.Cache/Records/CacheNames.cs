using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;
using Koan.Core.Hosting.App;
using Koan.Core.Naming;

namespace Koan.Cache.Records;

/// <summary>
/// The names the layer issues to its stores (cache layer 5, T4), over core's <see cref="IdentifierComposer"/>: the
/// host's namespace particle, then a role particle (<c>k</c> for a record, <c>t</c> for a tag index), then the key or
/// tag as the client bound it. Two applications on one store share no name; a record and a tag index never collide in
/// a store with one keyspace.
/// </summary>
/// <remarks>The host particle is the application code: <c>Koan:Application:Code</c> when set, else the code core derives
/// from the application's name, a slug that never holds the separator.</remarks>
internal sealed class CacheNames
{
    private const string Separator = "/";
    private readonly string _keyPrefix;
    private readonly string _tagPrefix;

    public CacheNames(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        Host = host;
        _keyPrefix = Prefix(host, "k");
        _tagPrefix = Prefix(host, "t");
        Generation = new CacheKeyName(Prefix(host, "g").TrimEnd(Separator[0]));
    }

    public CacheNames(ApplicationIdentitySnapshot application) : this(application.Code) { }

    /// <summary>The host namespace particle.</summary>
    public string Host { get; }

    /// <summary>The name of the record that holds a store's generation for this host (cache layer 12).</summary>
    public CacheKeyName Generation { get; }

    public CacheKeyName Key(CacheKey key) => new(_keyPrefix + key.Value);

    public CacheKeyName Tag(string tag) => new(_tagPrefix + tag);

    public IReadOnlyCollection<CacheKeyName> Tags(IReadOnlyCollection<string> tags)
    {
        if (tags.Count == 0) return [];
        var names = new CacheKeyName[tags.Count];
        var i = 0;
        foreach (var tag in tags) names[i++] = Tag(tag);
        return names;
    }

    /// <summary>The key a record name was issued for; null for a name this host did not issue as a record key.</summary>
    public CacheKey? KeyOf(CacheKeyName name)
        => name.Value is { } value && value.StartsWith(_keyPrefix, StringComparison.Ordinal) && value.Length > _keyPrefix.Length
            ? new CacheKey(value[_keyPrefix.Length..])
            : (CacheKey?)null;

    private static string Prefix(string host, string role)
        => IdentifierComposer.Compose(
            string.Empty,
            [
                new Particle(0, "host", host, ParticlePosition.Leading),
                new Particle(1, "role", role, ParticlePosition.Leading)
            ],
            new CompositionPolicy(Separator, VerbatimParticleFormatter.Instance));
}
