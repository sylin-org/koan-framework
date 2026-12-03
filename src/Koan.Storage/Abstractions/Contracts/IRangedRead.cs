namespace Koan.Storage.Abstractions;

/// <summary>A store that reads a byte range natively.</summary>
/// <remarks>The layer checks the arguments and owns what a range means (storage layer 3, Range meaning): the store
/// returns the bytes it holds from <c>from</c> to <c>to</c>, clamped to the object's end, and their length; a range that
/// starts past the end returns no bytes or fails with the store's native "not satisfiable".</remarks>
public interface IRangedRead
{
    /// <summary>Opens bytes <paramref name="from"/> to <paramref name="to"/> (inclusive; null reads to the end) and
    /// their length.</summary>
    Task<(Stream Stream, long? Length)> OpenReadRange(ContainerName container, ObjectKey key, long from, long? to, CancellationToken ct = default);
}
