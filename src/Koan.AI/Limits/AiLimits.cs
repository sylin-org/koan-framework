using Koan.AI.Catalog;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Limits;

/// <summary>
/// The one place a limit question is answered (Ai§4, amended by consultant ruling 2026-12-03): synchronous, no I/O,
/// read from data. A model's catalog entry answers when the source's last snapshot lists it with limits; otherwise the
/// profile's default limits do.
/// </summary>
public static class AiLimits
{
    /// <summary>The limits of <paramref name="model"/> on <paramref name="source"/>, or of its default model when
    /// <paramref name="model"/> is null.</summary>
    public static AiModelLimits Of(AiSourceSlot source, string? model = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Catalog.Last?.Find(model)?.Limits ?? source.Profile.DefaultLimits;
    }
}
