using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;

namespace Koan.Data.Abstractions.Annotations;

/// <summary>
/// What a member's access declarations say, folded once across the member and every property it overrides (SEC-0047):
/// its <see cref="FieldPolicy"/>, whether it is stored, whether embedding text leaves it out, and whether an agent input
/// may opt it back in. The one inheritance law for member access metadata, strictest wins: privileged when any
/// declaration says so, encrypted at rest when any declaration is a <see cref="ClassifiedAttribute"/>, and the most
/// restrictive <see cref="WirePolicy"/> any declaration names. An override that leaves an attribute off keeps what its
/// base declared, and a member that hides a base member of the same name (<c>new</c>) keeps that member's sensitivity
/// (<see cref="HiddenDeclarations(MemberInfo)"/>). The Entity descriptor folds its members with
/// <see cref="Of(IEnumerable{Attribute}, IEnumerable{Attribute}?)"/>; every other reader (an owned object, a DTO,
/// OpenAPI, MCP, AI) asks <see cref="Of(MemberInfo)"/>.
/// </summary>
public readonly record struct MemberFacts(
    FieldPolicy Policy,
    bool IsIgnored,
    bool IsEmbeddingIgnored,
    bool AllowsClassifiedAi)
{
    /// <summary>A member that declares none of it.</summary>
    public static readonly MemberFacts None = new(FieldPolicy.Open, false, false, false);

    /// <summary>
    /// The facts <paramref name="member"/> declares, on itself and on each property it overrides, with the sensitivity
    /// of each property it hides.
    /// <see cref="Attribute.GetCustomAttributes(MemberInfo, bool)"/> walks a property's override chain, which
    /// <c>MemberInfo.IsDefined</c> and <c>PropertyInfo.GetCustomAttributes</c> do not, so no reader asks them.
    /// </summary>
    public static MemberFacts Of(MemberInfo member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return Of(Attribute.GetCustomAttributes(member, inherit: true), HiddenDeclarations(member));
    }

    /// <summary>
    /// The declarations of every public instance property of the same name that <paramref name="member"/> hides
    /// (<c>new</c>) on a base type, each with its own override chain, nearest first. A hiding member is a new CLR member
    /// under the same field name, so its base's sensitivity still holds for it (SEC-0047); <see cref="Of(IEnumerable{Attribute}, IEnumerable{Attribute}?)"/>
    /// takes only the sensitivity declarations from them. Empty for a member that is not a property or hides nothing.
    /// </summary>
    public static IReadOnlyList<Attribute> HiddenDeclarations(MemberInfo member)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (member is not PropertyInfo property || property.GetIndexParameters().Length > 0) return Array.Empty<Attribute>();

        // The override chain is one member, which GetCustomAttributes(inherit: true) already walks.
        // A member is its getter's base definition, by declaring type and name (reflected types differ along the chain; AOT keeps no tokens).
        var chain = new HashSet<(Type?, string)>();
        if (property.GetGetMethod(nonPublic: true)?.GetBaseDefinition() is { } own) chain.Add((own.DeclaringType, own.Name));

        List<Attribute>? hidden = null;
        for (var type = property.DeclaringType?.BaseType; type is not null && type != typeof(object); type = type.BaseType)
        {
            var candidate = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .FirstOrDefault(p => p.GetIndexParameters().Length == 0 && string.Equals(p.Name, property.Name, StringComparison.Ordinal));
            if (candidate is null) continue;
            if (candidate.GetGetMethod(nonPublic: true)?.GetBaseDefinition() is { } definition
                && !chain.Add((definition.DeclaringType, definition.Name)))
                continue; // an overridden declaration of this member, not a hidden one
            (hidden ??= []).AddRange(Attribute.GetCustomAttributes(candidate, inherit: true));
        }

        return hidden is null ? Array.Empty<Attribute>() : hidden.AsReadOnly();
    }

    /// <summary>
    /// The facts a member's declarations say together, nearest declaration first (as
    /// <see cref="Attribute.GetCustomAttributes(MemberInfo, bool)"/> lists them). A pure fold: the order decides only the
    /// <see cref="FieldPolicy.Category"/> of a member classified more than once, which is the nearest one.
    /// </summary>
    public static MemberFacts Of(IEnumerable<Attribute> declarations) => Of(declarations, hidden: null);

    /// <summary>
    /// The facts of a member's own declarations together with those of the members it hides
    /// (<see cref="HiddenDeclarations(MemberInfo)"/>). From a hidden member only sensitivity counts
    /// (<see cref="PrivilegedAttribute"/>, <see cref="ClassifiedAttribute"/>, their wire policy, <see cref="ServerOwnedAttribute"/>),
    /// strictest wins: whether the new member is stored, embedded or opted in to AI is its own declaration.
    /// </summary>
    public static MemberFacts Of(IEnumerable<Attribute> declarations, IEnumerable<Attribute>? hidden)
    {
        ArgumentNullException.ThrowIfNull(declarations);
        if (hidden is not null)
            declarations = declarations.Concat(hidden.Where(static declaration => declaration is PrivilegedAttribute or ServerOwnedAttribute));
        var privileged = false;
        var encrypted = false;
        var serverOwned = false;
        var wire = WirePolicy.Authorized;
        ClassificationCategory? category = null;
        var ignored = false;
        var embeddingIgnored = false;
        var allowsAi = false;
        foreach (var declaration in declarations)
        {
            switch (declaration)
            {
                case PrivilegedAttribute sensitive:
                    privileged = true;
                    if (sensitive is ClassifiedAttribute classified)
                    {
                        encrypted = true;
                        category ??= classified.Category;
                    }

                    if (sensitive.Wire == WirePolicy.ServerOwned) serverOwned = true;
                    if (Restriction(sensitive.Wire) > Restriction(wire)) wire = sensitive.Wire;
                    break;
                case ServerOwnedAttribute:
                    serverOwned = true;
                    break;
                case NotMappedAttribute or IgnoreStorageAttribute:
                    ignored = true;
                    break;
                case IEmbeddingIgnoreAttribute:
                    embeddingIgnored = true;
                    break;
                case IAllowClassifiedAiAttribute:
                    allowsAi = true;
                    break;
            }
        }

        // A server-owned member with no sensitivity is read like WirePolicy.Authorized and never bound (SEC-0044).
        var policy = privileged
            ? new FieldPolicy(true, encrypted, wire, category, IsServerOwned: serverOwned)
            : serverOwned
                ? new FieldPolicy(false, false, WirePolicy.ServerOwned, null, IsServerOwned: true)
                : FieldPolicy.Open;
        return new MemberFacts(policy, ignored, embeddingIgnored, allowsAi);
    }

    // How much a wire policy withholds from a reader: Authorized and ServerOwned are read alike (ServerOwned also refuses
    // binding, which IsServerOwned keeps), Redact strips the read, WriteOnly also keeps it from every agent.
    private static int Restriction(WirePolicy wire) => wire switch
    {
        WirePolicy.Authorized => 0,
        WirePolicy.ServerOwned => 1,
        WirePolicy.Redact => 2,
        WirePolicy.WriteOnly => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(wire), wire, "WirePolicy is a closed set: Authorized, ServerOwned, Redact, WriteOnly."),
    };
}
