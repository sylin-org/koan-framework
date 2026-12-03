using System;
using System.Threading;
using System.Threading.Tasks;

namespace Koan.Cache.Abstractions.Stores;

/// <summary>
/// A store that keeps a record past its removal instant until something removes it (cache layer 4). The layer calls
/// it on a schedule, on the host clock; a store without it keeps such records until they are read, and the layer's read
/// check hides them.
/// </summary>
public interface IExpirySweep
{
    /// <summary>Removes every record whose removal instant is at or before <paramref name="now"/>, and nothing else;
    /// returns how many it removed.</summary>
    ValueTask<int> RemoveExpired(DateTimeOffset now, CancellationToken ct);
}
