using System.Security.Cryptography;
using System.Text;
using Koan.Core.Naming;

namespace Koan.Communication.Adapters;

/// <summary>
/// The names the layer issues to a broker for one mesh (messaging T2), over core's <see cref="IdentifierComposer"/>
/// under the adapter's <see cref="CommunicationProfile.Names"/> grammar: the mesh's root, then the lane, the hashed
/// channel, group and contract, and a dead-letter suffix. An adapter uses them as given and composes none of its own; a
/// name past the grammar's byte limit is clamped with a hash, so it stays unique.
/// </summary>
public sealed class CommunicationNames
{
    private const string Separator = ".";
    private const string Prefix = "koan.communication";
    private const string Generation = "v4";
    private const string DeadLetterSuffix = "dead-letter";
    private const string DefaultMeshSlug = "koan-app";
    private readonly CompositionPolicy _policy;

    /// <summary>Issues names for <paramref name="mesh"/> under <paramref name="grammar"/>.</summary>
    public CommunicationNames(string mesh, NameGrammar grammar)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mesh);
        ArgumentNullException.ThrowIfNull(grammar);
        Mesh = mesh;
        _policy = new CompositionPolicy(Separator, VerbatimParticleFormatter.Instance, grammar.MaxBytes);
        Root = Compose(Prefix, new Particle(0, "mesh", Slug(mesh)), new Particle(1, "generation", Generation));
        DeadLetterRoot = Compose(Root, new Particle(0, "role", DeadLetterSuffix));
    }

    /// <summary>The mesh the names belong to.</summary>
    public string Mesh { get; }

    /// <summary>The mesh's root: where its publications go (an exchange, a channel prefix).</summary>
    public string Root { get; }

    /// <summary>Where the mesh's dead letters go.</summary>
    public string DeadLetterRoot { get; }

    /// <summary>The broker queue of <paramref name="queue"/>.</summary>
    public string Queue(BoundQueue queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        return Compose(Root, QueueParticles(queue, role: null));
    }

    /// <summary>The dead-letter queue of <paramref name="queue"/>.</summary>
    public string DeadLetter(BoundQueue queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        return Compose(Root, QueueParticles(queue, DeadLetterSuffix));
    }

    /// <summary>The route a publication of <paramref name="contractId"/> on a lane and channel travels by.</summary>
    public string Route(CommunicationLane lane, string channel, string contractId)
        => Compose(
            Lane(lane),
            new Particle(0, "channel", "channel" + Separator + Hash(channel)),
            new Particle(1, "contract", "contract" + Separator + Hash(contractId)));

    private static Particle[] QueueParticles(BoundQueue queue, string? role) =>
    [
        new(0, "lane", Lane(queue.Lane)),
        new(1, "channel", "channel" + Separator + Hash(queue.Channel)),
        new(2, "group", "group" + Separator + Hash(queue.GroupId)),
        new(3, "contract", Hash(queue.ContractId)),
        new(4, "role", role)
    ];

    private string Compose(string anchor, params ReadOnlySpan<Particle> particles)
        => IdentifierComposer.Compose(anchor, particles, _policy);

    private static string Lane(CommunicationLane lane) => lane.ToString().ToLowerInvariant();

    private static string Slug(string value)
    {
        var chars = value.ToLowerInvariant().Select(static ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray();
        var slug = new string(chars).Trim('-');
        return slug.Length == 0 ? DefaultMeshSlug : slug;
    }

    private static string Hash(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..24].ToLowerInvariant();
}
