using Koan.Core.Failures;

namespace Koan.Data.Abstractions.Failures;

/// <summary>
/// The failure kinds Data adds over the core <see cref="AdapterFailureKind"/>: only what Data means and core does
/// not. Each refines exactly one core kind, so a reader that knows only core still decides correctly.
/// </summary>
public enum DataFailureKind
{
    /// <summary>A value the Entity declares unique, or its primary key, is already in use. Refines
    /// <see cref="AdapterFailureKind.Conflict"/>.</summary>
    UniqueConflict,

    /// <summary>A write addressed a record in another scope than the operation's. Refines
    /// <see cref="AdapterFailureKind.Forbidden"/>.</summary>
    CrossScope
}
