namespace Koan.Data.Abstractions.Annotations;

/// <summary>
/// Declares a FACT: this property holds data of a given classification <see cref="Category"/> (PII / PHI / …).
/// When <c>Koan.Classification</c> is referenced, its current runtime protects writable string values at rest through
/// Data's write/read chokepoint. The entity declares the fact only; no crypto or storage policy lives on the entity.
/// <see cref="PiiAttribute"/> / <see cref="PhiAttribute"/> /
/// <see cref="PciAttribute"/> / <see cref="SecretAttribute"/> are sugar over this extensible primitive. ARCH-0098 §2.
/// </summary>
/// <remarks>
/// Multi-use, as every sensitivity declaration is (SEC-0047): an override that restates one does not hide what the
/// property it overrides declared, so <see cref="MemberFacts"/> folds them all and the strictest wins. Each sugar form
/// states its own usage, because the runtime reads an attribute's usage from the attribute type itself.
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
public class ClassifiedAttribute : PrivilegedAttribute
{
    /// <summary>Declares the property's classification category by its stable token (e.g. <c>"pii"</c>).</summary>
    public ClassifiedAttribute(string category)
    {
        if (string.IsNullOrWhiteSpace(category))
            throw new ArgumentException("A classification category must be a non-empty string.", nameof(category));
        Category = new ClassificationCategory(category);
    }

    /// <summary>The declared category fact. A classified member is encrypted at rest when <c>Koan.Classification</c> is active.</summary>
    public ClassificationCategory Category { get; }

}

/// <summary>Sugar for <c>[Classified("pii")]</c> — Personally Identifiable Information.</summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
public sealed class PiiAttribute : ClassifiedAttribute
{
    public PiiAttribute() : base("pii") { }
}

/// <summary>Sugar for <c>[Classified("phi")]</c> — Protected Health Information (HIPAA).</summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
public sealed class PhiAttribute : ClassifiedAttribute
{
    public PhiAttribute() : base("phi") { }
}

/// <summary>Sugar for <c>[Classified("pci")]</c> — Payment Card Industry data (PCI-DSS).</summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
public sealed class PciAttribute : ClassifiedAttribute
{
    public PciAttribute() : base("pci") { }
}

/// <summary>Sugar for <c>[Classified("secret")]</c> — a write-only secret value.</summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
public sealed class SecretAttribute : ClassifiedAttribute
{
    public SecretAttribute() : base("secret")
    {
        Wire = WirePolicy.WriteOnly;
    }
}
