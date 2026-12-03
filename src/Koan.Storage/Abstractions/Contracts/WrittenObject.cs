namespace Koan.Storage.Abstractions;

/// <summary>
/// What a store states about an object it has just written: its entity tag and last change, as its <c>Head</c> would
/// report them, so the layer never asks again for what the store already answered. Null where the store states none.
/// </summary>
public sealed record WrittenObject(string? ETag, DateTimeOffset? LastModified)
{
    /// <summary>A write about which the store states nothing.</summary>
    public static WrittenObject Unstated { get; } = new(null, null);
}
