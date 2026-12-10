using System.Text;
using Koan.Core.Naming;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Naming;

/// <summary>
/// The one issuer of container names (data 6, Names): it turns an <c>(entity, partition)</c> pair into a
/// <see cref="ContainerName"/> under the store's announced <see cref="StorageNamingCapability"/> and its name grammar
/// (<see cref="INamingProvider.Names"/>, which a source binding's node carries as <c>AdapterProfile.Names</c>). Both
/// planes ask once per storage variant (<see cref="StorageVariants"/>); a name no variant serves is composed unmemoized.
/// The anchor is the
/// descriptor's storage binding (<c>[Storage(Name)]</c>, else <c>[StorageName]</c>, else the convention); the composition
/// (anchor, partition particle, container-name particles, byte clamp) is core's <see cref="IdentifierComposer"/>. Only
/// the partition token rendering is data-specific. A separate-container axis (ARCH-0101 §3) contributes a particle
/// through <see cref="StorageNameParticleRegistry"/>, folded here so the axis renders the same wherever a name is issued.
/// </summary>
public static class StorageNameGenerator
{
    /// <summary>
    /// The container name for <paramref name="entityType"/>, composed now and not memoized, under <paramref name="names"/>
    /// (unbounded when null). <paramref name="source"/> is the Database-mode routed source (ARCH-0103, the vector plane):
    /// a real, non-default source is folded in as a leading particle. The ambient container-name particles are gathered
    /// from <paramref name="services"/>. A name an Entity's storage variants serve is issued once by them instead.
    /// </summary>
    public static ContainerName Compose(
        Type entityType,
        string? partition,
        StorageNamingCapability capability,
        NameGrammar? names = null,
        string? source = null,
        IServiceProvider? services = null)
        => Compose(
            entityType,
            string.IsNullOrWhiteSpace(partition) ? null : partition.Trim(),
            NormalizeSource(source),
            StorageNameParticleRegistry.Gather(entityType, services),
            capability,
            names ?? NameGrammar.Unbounded);

    /// <summary>
    /// A storage variant's name: <paramref name="entityType"/> under <paramref name="partition"/>, the normalized routed
    /// <paramref name="source"/> and the container-name particles <paramref name="extras"/> already gathered for the
    /// variant's key.
    /// </summary>
    internal static ContainerName Compose(
        Type entityType,
        string? partition,
        string? source,
        Particle[] extras,
        StorageNamingCapability capability,
        NameGrammar names)
        => new(Compose(AnchorOf(entityType, capability, names), partition, source, capability, names, extras));

    /// <summary>
    /// The anchor (base name) of <paramref name="entityType"/>: the descriptor's <c>[Storage(Name)]</c>, else its
    /// <c>[StorageName]</c>, else the convention under <paramref name="style"/> (or the type's <c>[StorageNaming]</c>),
    /// <paramref name="separator"/> and <paramref name="casing"/>. A closed generic over Entities anchors on its type
    /// arguments (DATA-0104): <c>join("--", Anchor(arg)) + "-" + case(simple name)</c>, so each closure stays distinct
    /// and every name is legal on every backend.
    /// </summary>
    public static string Anchor(Type entityType, StorageNamingStyle style, string separator, NameCasing casing)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        var binding = EntityDescriptor.TryFor(entityType, out var descriptor) ? descriptor.Storage : null;
        if (!string.IsNullOrWhiteSpace(binding?.Name)) return binding.Name.Trim();

        if (entityType.IsGenericType && !entityType.IsGenericTypeDefinition)
        {
            var anchor = string.Join("--", entityType.GetGenericArguments().Select(argument => Anchor(argument, style, separator, casing)));
            return anchor + "-" + casing.Apply(SimpleName(entityType));
        }

        switch (binding?.NamingStyle ?? style)
        {
            case StorageNamingStyle.FullNamespace:
                return casing.Apply(ReplaceDot(FullName(entityType), separator));
            case StorageNamingStyle.HashedNamespace:
                // {ClassName}_{hash(declaring context)}: readable and short, and two types sharing a simple name stay
                // distinct. The join is a fixed underscore; the separator joins namespace paths, which this style lacks.
                var name = casing.Apply(entityType.Name);
                var context = NamespaceKey(entityType);
                return string.IsNullOrEmpty(context) ? name : name + "_" + IdentifierComposer.Hash(context);
            default:
                return casing.Apply(entityType.Name);
        }
    }

    /// <summary>Issues a stored field name token (data §4, Names).</summary>
    public static FieldName IssueFieldName(string storedName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storedName);
        foreach (var ch in storedName)
        {
            if (char.IsControl(ch))
                throw new NotSupportedException(
                    $"Field name '{storedName}' contains a control character, which a store cannot address safely (DATA-0187).");
        }
        return new FieldName(storedName);
    }

    /// <summary>
    /// Issues a physical index name for container <paramref name="containerName"/> under <paramref name="names"/>.
    /// </summary>
    public static IndexName IssueIndexName(
        string containerName,
        string? explicitName,
        IReadOnlyList<string> members,
        bool unique,
        NameGrammar? names = null,
        bool partitioned = false,
        IReadOnlyList<string>? scopeLeading = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);
        return IssueIndexName(new ContainerName(containerName), explicitName, members, unique, names, partitioned, scopeLeading);
    }

    /// <summary>
    /// Issues a physical index name under <paramref name="names"/>, using <paramref name="explicitName"/> when supplied
    /// or composing from <paramref name="container"/>, uniqueness prefix, <paramref name="scopeLeading"/>, and
    /// <paramref name="members"/>.
    /// </summary>
    public static IndexName IssueIndexName(
        ContainerName container,
        string? explicitName,
        IReadOnlyList<string> members,
        bool unique,
        NameGrammar? names = null,
        bool partitioned = false,
        IReadOnlyList<string>? scopeLeading = null)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(members);
        var effective = names ?? NameGrammar.Unbounded;
        var policy = new CompositionPolicy("_", VerbatimParticleFormatter.Instance, effective.MaxBytes, effective.AllowedCharacters);
        var scopeSuffix = scopeLeading is { Count: > 0 } ? string.Join('_', scopeLeading) : null;

        if (!string.IsNullOrWhiteSpace(explicitName))
        {
            var anchorExplicit = effective.Casing.Apply(explicitName.Trim());
            var explicitParticles = new List<Particle>(2);
            if (scopeSuffix is not null)
                explicitParticles.Add(new Particle(0, "scope", effective.Casing.Apply(scopeSuffix)));
            if (partitioned)
                explicitParticles.Add(new Particle(1, "table", IdentifierComposer.Hash(container.Value)));
            return new IndexName(IdentifierComposer.Compose(
                anchorExplicit,
                explicitParticles.Count == 0 ? ReadOnlySpan<Particle>.Empty : System.Runtime.InteropServices.CollectionsMarshal.AsSpan(explicitParticles),
                policy));
        }

        var prefix = unique ? "UX" : "IX";
        var anchor = effective.Casing.Apply($"{prefix}_{container.Value}");
        var count = members.Count + (scopeSuffix is not null ? 1 : 0);
        var particles = new Particle[count];
        var cursor = 0;
        if (scopeSuffix is not null)
            particles[cursor++] = new Particle(0, "scope", effective.Casing.Apply(scopeSuffix));
        for (var i = 0; i < members.Count; i++)
            particles[cursor++] = new Particle(i + 1, $"m{i}", effective.Casing.Apply(members[i]));
        return new IndexName(IdentifierComposer.Compose(anchor, particles, policy));
    }

    /// <summary>
    /// Issues the physical index name for an entity's lexical search structure (<c>LX_&lt;container&gt;</c>) under
    /// <paramref name="names"/>.
    /// </summary>
    public static IndexName IssueLexicalIndexName(string containerName, NameGrammar? names = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);
        return IssueLexicalIndexName(new ContainerName(containerName), names);
    }

    /// <summary>
    /// Issues the physical index name for an entity's lexical search structure (<c>LX_&lt;container&gt;</c>) under
    /// <paramref name="names"/>.
    /// </summary>
    public static IndexName IssueLexicalIndexName(ContainerName container, NameGrammar? names = null)
    {
        ArgumentNullException.ThrowIfNull(container);
        var effective = names ?? NameGrammar.Unbounded;
        var policy = new CompositionPolicy("_", VerbatimParticleFormatter.Instance, effective.MaxBytes, effective.AllowedCharacters);
        var anchor = effective.Casing.Apply($"LX_{container.Value}");
        return new IndexName(IdentifierComposer.Compose(anchor, ReadOnlySpan<Particle>.Empty, policy));
    }

    // The store's runtime override (a configured collection name) wins, as it always has; no issued name changes in D3.
    private static string AnchorOf(Type entityType, StorageNamingCapability capability, NameGrammar names)
        => capability.NameOverride?.Invoke(entityType) is { Length: > 0 } overridden
            ? overridden.Trim()
            : Anchor(entityType, capability.Style, capability.Separator, names.Casing);

    internal static string? NormalizeSource(string? source)
        => string.IsNullOrWhiteSpace(source) || string.Equals(source, "Default", StringComparison.OrdinalIgnoreCase) ? null : source.Trim();

    // The ambient container-name particles' signature for a memo key; "" when there are none. extras is pre-sorted.
    internal static string AxisKey(Particle[] extras)
    {
        if (extras.Length == 0) return "";
        var sb = new StringBuilder();
        for (var i = 0; i < extras.Length; i++)
        {
            if (i > 0) sb.Append('|');
            sb.Append(extras[i].Axis).Append('=').Append(extras[i].Value ?? "");
        }
        return sb.ToString();
    }

    private static string Compose(string baseName, string? partition, string? source, StorageNamingCapability cap, NameGrammar names, Particle[] extras)
    {
        // The partition token rendering is the store's PartitionTokenPolicy, applied to every particle. A store that
        // isolates the partition natively (EncodePartitionInName = false, the Couchbase scope) contributes no partition
        // particle; container-name particles still fold in around the anchor.
        var policy = new CompositionPolicy(
            cap.PartitionSeparator.ToString(),
            new PartitionParticleFormatter(cap.Partition),
            names.MaxBytes,
            names.AllowedCharacters);

        // A partition is one name however it is cased: it takes its one spelling here, for every store, so "Acme" and
        // "acme" are the same partition on a store that keeps letter case and on one that folds it (ARCH-0159).
        var trimmed = Koan.Core.Naming.PartitionName.Normalize(partition);
        var hasPartition = cap.EncodePartitionInName && !string.IsNullOrEmpty(trimmed);
        var hasSource = !string.IsNullOrEmpty(source);

        if (extras.Length == 0 && !hasSource)
        {
            if (!hasPartition)
                return IdentifierComposer.Compose(baseName, ReadOnlySpan<Particle>.Empty, policy);
            Span<Particle> only = [new Particle(0, "partition", trimmed)];
            return IdentifierComposer.Compose(baseName, only, policy);
        }

        // ARCH-0101 §8: a container-name particle value maps injectively to its token under this store's policy, or two
        // distinct axis values would share one physical container. The same rule guards the routed source.
        for (var e = 0; e < extras.Length; e++)
        {
            if (!cap.Partition.IsInjective(extras[e].Value))
                throw new ArgumentException(
                    $"Container-name particle axis '{extras[e].Axis}' value '{extras[e].Value}' is not identifier-injective " +
                    "under this adapter's naming policy: a lossy / case-folded value could collapse two distinct scopes into " +
                    "one physical container. Use a GUID or an already-canonical token (letters/digits/-._, and lower-case on " +
                    "a case-folding store).");
        }

        if (hasSource && !cap.Partition.IsInjective(source))
            throw new ArgumentException(
                $"Database-mode routed source '{source}' is not identifier-injective under this adapter's naming policy: " +
                "a lossy / case-folded source value could collapse two distinct sources into one physical collection. " +
                "Use a GUID or an already-canonical token (letters/digits/-._, and lower-case on a case-folding store).");

        // The source leads (source_anchor#partition) so it composes with a container-name axis and the trailing partition.
        var particles = new Particle[extras.Length + (hasPartition ? 1 : 0) + (hasSource ? 1 : 0)];
        var i = 0;
        if (hasSource) particles[i++] = new Particle(-1, "source", source, ParticlePosition.Leading, cap.PartitionSeparator.ToString());
        if (hasPartition) particles[i++] = new Particle(0, "partition", trimmed);
        Array.Copy(extras, 0, particles, i, extras.Length);
        return IdentifierComposer.Compose(baseName, particles, policy);
    }

    private static string SimpleName(Type type)
    {
        var name = type.Name;
        var tick = name.IndexOf('`');
        return tick >= 0 ? name[..tick] : name;
    }

    private static string FullName(Type entityType)
        => entityType.FullName ?? (string.IsNullOrEmpty(entityType.Namespace)
            ? entityType.Name
            : entityType.Namespace + "." + entityType.Name);

    // The namespace and declaring types before the simple name, so same-named types in different contexts differ.
    private static string NamespaceKey(Type entityType)
    {
        var full = FullName(entityType);
        var simple = entityType.Name;
        if (full.Length > simple.Length && full.EndsWith(simple, StringComparison.Ordinal))
            return full[..^simple.Length].TrimEnd('.', '+');
        return entityType.Namespace ?? "";
    }

    private static string ReplaceDot(string input, string separator)
        => string.IsNullOrEmpty(separator) ? input : input.Replace('.', separator[0]);
}
