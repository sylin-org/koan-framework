using System.Reflection;

namespace Koan.Data.Abstractions.Annotations;

/// <summary>
/// Controls how a <see cref="PrivilegedAttribute"/> or <see cref="ClassifiedAttribute"/> property
/// behaves on external wire surfaces (REST/JSON responses and caller query paths).
/// </summary>
public enum WirePolicy
{
    /// <summary>Serialized when the caller's <c>[Access]</c> admission allows read.</summary>
    Authorized = 0,

    /// <summary>Accepted on input when allowed, never emitted or queryable on REST output or sent to AI.</summary>
    WriteOnly = 1,

    /// <summary>Accepted on input when allowed, stripped on REST output and caller query paths.</summary>
    Redact = 2,

    /// <summary>
    /// Read like <see cref="Authorized"/>, never bound from wire input (SEC-0044): the server sets it, a client may only
    /// send back the value it read. <see cref="ServerOwnedAttribute"/> declares it without marking the member sensitive.
    /// </summary>
    ServerOwned = 3
}

/// <summary>
/// Declares a FACT: this property holds sensitive data that must be excluded from ambient/broadcast
/// surfaces (SSE, MCP, vector metadata, AI prompts/embeddings, Canon footprints) unless explicitly
/// opted in, while remaining plaintext in storage unless annotated with <see cref="ClassifiedAttribute"/>. Encryption at
/// rest is what a <see cref="ClassifiedAttribute"/> is, never a setting a subclass overrides (SEC-0047). Every
/// declaration on the member and on each property it overrides counts, strictest wins (<see cref="MemberFacts"/>): the
/// attribute is multi-use so an override that restates it does not hide its base's declaration.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
public class PrivilegedAttribute : Attribute, IEntityDeclaration
{
    /// <summary>Wire visibility posture on REST endpoints.</summary>
    public WirePolicy Wire { get; init; } = WirePolicy.Authorized;
}

/// <summary>
/// Resolved sensitivity and wire policy for a CLR member. <paramref name="IsServerOwned"/> records a
/// <see cref="ServerOwnedAttribute"/>, which composes with a sensitivity declaration's read policy.
/// </summary>
public readonly record struct FieldPolicy(
    bool IsPrivileged,
    bool EncryptAtRest,
    WirePolicy Wire,
    ClassificationCategory? Category,
    bool IsServerOwned = false)
{
    /// <summary>Unrestricted policy for members with no <see cref="PrivilegedAttribute"/>.</summary>
    public static readonly FieldPolicy Open = new(false, false, WirePolicy.Authorized, null);

    /// <summary>True when REST wire output and caller filter/sort queries must never disclose this member.</summary>
    public bool IsWireReadDenied => IsPrivileged && Wire is WirePolicy.WriteOnly or WirePolicy.Redact;

    /// <summary>
    /// True when no caller may bind this member from wire input (SEC-0044): an absent value keeps the stored one, an
    /// equal value is accepted, any other value is refused. Trusted code (<c>Save()</c>) still sets it.
    /// </summary>
    public bool IsWireWriteDenied => IsServerOwned || Wire == WirePolicy.ServerOwned;

    /// <summary>True when AI prompts/understanding/embeddings must never receive this member even with <c>[AllowClassifiedAi]</c>.</summary>
    public bool IsNeverForAi => IsPrivileged && Wire == WirePolicy.WriteOnly;

    /// <summary>
    /// Whether this member's value may leave the Entity in the clear on <paramref name="egress"/> (SEC-0045): the one
    /// question every egress asks.
    /// <list type="bullet">
    /// <item><see cref="Egress.Wire"/>: unless <see cref="IsWireReadDenied"/> (<c>WriteOnly</c> or <c>Redact</c>).</item>
    /// <item><see cref="Egress.Agent"/> and <see cref="Egress.Index"/>: unless the member is privileged. An agent input
    /// opts a privileged member back in with <c>[AllowClassifiedAi]</c>, never past <see cref="IsNeverForAi"/>.</item>
    /// <item><see cref="Egress.Message"/>: unless it is encrypted at rest (a message carries it in its stored form,
    /// ciphertext) or write-only (a message omits it).</item>
    /// <item><see cref="Egress.Cache"/>: unless it is encrypted at rest.</item>
    /// </list>
    /// </summary>
    public bool MayLeave(Egress egress) => egress switch
    {
        Egress.Wire => !IsWireReadDenied,
        Egress.Agent => !IsPrivileged,
        Egress.Index => !IsPrivileged,
        Egress.Message => !EncryptAtRest && !(IsPrivileged && Wire == WirePolicy.WriteOnly),
        Egress.Cache => !EncryptAtRest,
        _ => throw new ArgumentOutOfRangeException(nameof(egress), egress, "Egress is a closed set: Wire, Agent, Index, Message, Cache."),
    };

    /// <summary>
    /// The effective <see cref="FieldPolicy"/> of <paramref name="member"/>: <see cref="MemberFacts.Of(MemberInfo)"/>'s
    /// policy, folded across the member and every property it overrides (SEC-0047). An Entity member's policy is folded
    /// once on the descriptor (Koan.Data.Core's <c>EntityMember.Policy</c>) by the same fold; this reads a member that is not one.
    /// </summary>
    public static FieldPolicy Resolve(MemberInfo member) => MemberFacts.Of(member).Policy;
}
