namespace Koan.Data.Abstractions.Pipeline;

/// <summary>
/// The one ambient frame a legacy record store reads during a call (adapter convergence D5b): the operation being
/// served, and the managed-field values the current write stamps. It replaces the separate write-scope and
/// current-operation AsyncLocals, so a store reads one coherent frame. Only the record pipeline's legacy store path
/// (<c>Koan.Data.Core.Stores.LegacyPath</c>) sets it, plus the vector facade for its own plane; D5c gives primitive
/// stores everything explicitly, and the remaining connector readers leave with their phase-3 family rebuild.
/// </summary>
internal static class LegacyStoreAmbient
{
    /// <summary>One frame: the operation (a <c>DataOperationContext</c>, typed loosely because it lives in
    /// Koan.Data.Core), the guarded isolation values, and the unguarded operation overrides.</summary>
    internal sealed record Frame(
        object? Operation,
        IReadOnlyDictionary<string, object?>? Values,
        IReadOnlyDictionary<string, object?>? Overrides);

    private static readonly AsyncLocal<Frame?> _current = new();

    /// <summary>The frame in force, or <c>null</c> outside every operation and write.</summary>
    internal static Frame? Current => _current.Value;

    /// <summary>Makes <paramref name="next"/> the frame in force and returns the one it replaced, which the caller
    /// restores with <see cref="Restore"/> when its call ends.</summary>
    internal static Frame? Swap(Frame? next)
    {
        var previous = _current.Value;
        _current.Value = next;
        return previous;
    }

    /// <summary>Restores a frame <see cref="Swap"/> returned.</summary>
    internal static void Restore(Frame? previous) => _current.Value = previous;
}
