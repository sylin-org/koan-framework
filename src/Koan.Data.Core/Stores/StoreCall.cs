namespace Koan.Data.Core.Stores;

/// <summary>
/// What a store write carries beside its rows (adapter convergence D5b): the guarded isolation values the write stamps
/// and verifies, and the unguarded operation-override values it stamps only (soft delete's state field).
/// <see cref="None"/> carries neither.
/// </summary>
internal readonly record struct StoreCall(
    IReadOnlyDictionary<string, object?>? Values,
    IReadOnlyDictionary<string, object?>? Overrides)
{
    /// <summary>A write that stamps nothing.</summary>
    public static StoreCall None => default;

    /// <summary>Whether the write carries no values at all.</summary>
    public bool IsNone => Values is null && Overrides is null;
}
