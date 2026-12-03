namespace Koan.Core.Failures;

/// <summary>
/// What one native code means: the core <see cref="Kind"/> that every reader understands, and, when the adapter's
/// family distinguishes more than core does, the family's own kind over it.
/// </summary>
/// <remarks>
/// <para>A family adds kinds by declaring its own enum (data's <c>DataFailureKind.UniqueConflict</c>) and pairing each
/// value with the core kind it refines (a unique conflict is a <see cref="AdapterFailureKind.Conflict"/>). Code that
/// knows the family matches the family kind with a constant pattern
/// (<c>meaning.FamilyKind is DataFailureKind.UniqueConflict</c>); code that does not reads <see cref="Kind"/> and
/// still decides correctly. Core never needs to know which families exist.</para>
/// <para>A core kind converts implicitly, so a map entry or a family type that needs no refinement writes the kind
/// alone. The default value means <see cref="AdapterFailureKind.Unknown"/>.</para>
/// </remarks>
public readonly record struct FailureMeaning
{
    /// <summary>A meaning with a core kind and, optionally, the family kind that refines it.</summary>
    /// <param name="kind">The core kind every reader understands.</param>
    /// <param name="familyKind">The family's own kind over <paramref name="kind"/>, or null. It must be a value of
    /// the family's enum, not an <see cref="AdapterFailureKind"/>.</param>
    public FailureMeaning(AdapterFailureKind kind, Enum? familyKind = null)
    {
        if (familyKind is AdapterFailureKind)
        {
            throw new ArgumentException(
                "A family kind refines a core kind; pass the core kind as the kind and leave the family kind null.",
                nameof(familyKind));
        }

        if (familyKind is not null && kind == AdapterFailureKind.Unknown)
        {
            throw new ArgumentException(
                "A family kind must name the core kind it refines; Unknown refines nothing.",
                nameof(kind));
        }

        Kind = kind;
        FamilyKind = familyKind;
    }

    /// <summary>The core kind.</summary>
    public AdapterFailureKind Kind { get; }

    /// <summary>The family's own kind over <see cref="Kind"/>, or null when the family adds nothing here.</summary>
    public Enum? FamilyKind { get; }

    /// <summary>The meaning of a core kind with no family refinement.</summary>
    public static implicit operator FailureMeaning(AdapterFailureKind kind) => new(kind);
}
