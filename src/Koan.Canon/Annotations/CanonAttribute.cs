using System;

namespace Koan.Canon;

/// <summary>
/// Declares canonical model specific behaviours, such as auditing.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class CanonAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CanonAttribute"/> class.
    /// </summary>
    /// <param name="audit">True to enable audit logging for the canonical type.</param>
    public CanonAttribute(bool audit = false)
    {
        Audit = audit;
    }

    /// <summary>
    /// Gets a value indicating whether auditing is enabled for the canonical type.
    /// </summary>
    public bool Audit { get; }

    /// <summary>
    /// When true, an arrival whose match keys resolve to two or more existing canonical records is held
    /// for review (<see cref="HoldReason.Refused"/>, Matching phase) instead of unioning them; both
    /// records stay unchanged. The default (false) keeps auto-union. Arrivals matching zero or one
    /// existing record are never affected.
    /// </summary>
    public bool HoldOnUnion { get; init; }
}
