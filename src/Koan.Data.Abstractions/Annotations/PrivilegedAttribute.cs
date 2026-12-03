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
    Redact = 2
}

/// <summary>
/// Declares a FACT: this property holds sensitive data that must be excluded from ambient/broadcast
/// surfaces (SSE, MCP, vector metadata, AI prompts/embeddings, Canon footprints) unless explicitly
/// opted in, while remaining plaintext in storage unless annotated with <see cref="ClassifiedAttribute"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public class PrivilegedAttribute : Attribute, IEntityDeclaration
{
    /// <summary>True when storage must encrypt this property at rest (<see cref="ClassifiedAttribute"/>).</summary>
    public virtual bool EncryptAtRest => false;

    /// <summary>Wire visibility posture on REST endpoints.</summary>
    public WirePolicy Wire { get; init; } = WirePolicy.Authorized;
}

/// <summary>
/// Resolved sensitivity and wire policy for a CLR member.
/// </summary>
public readonly record struct FieldPolicy(
    bool IsPrivileged,
    bool EncryptAtRest,
    WirePolicy Wire,
    ClassificationCategory? Category)
{
    /// <summary>Unrestricted policy for members with no <see cref="PrivilegedAttribute"/>.</summary>
    public static readonly FieldPolicy Open = new(false, false, WirePolicy.Authorized, null);

    /// <summary>True when REST wire output and caller filter/sort queries must never disclose this member.</summary>
    public bool IsWireReadDenied => IsPrivileged && Wire is WirePolicy.WriteOnly or WirePolicy.Redact;

    /// <summary>True when AI prompts/understanding/embeddings must never receive this member even with <c>[AllowClassifiedAi]</c>.</summary>
    public bool IsNeverForAi => IsPrivileged && Wire == WirePolicy.WriteOnly;

    /// <summary>Resolves the effective <see cref="FieldPolicy"/> for <paramref name="member"/>.</summary>
    public static FieldPolicy Resolve(MemberInfo member)
    {
        ArgumentNullException.ThrowIfNull(member);
        var attr = member.GetCustomAttribute<PrivilegedAttribute>(inherit: true);
        if (attr is null) return Open;

        var category = attr is ClassifiedAttribute classified ? classified.Category : (ClassificationCategory?)null;
        return new FieldPolicy(true, attr.EncryptAtRest, attr.Wire, category);
    }
}
