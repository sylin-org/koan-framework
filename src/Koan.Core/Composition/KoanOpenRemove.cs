using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Koan.Core.Composition;

/// <summary>
/// ARCH-0157 — an Entity whose removal any caller may reach is announced once at start as a warning naming each one, in every
/// environment. The host always starts: SEC-0020's default is the application's to keep or to narrow, and the framework's part is
/// to make the consequence visible, in the log here and in the exposure fact.
/// </summary>
internal static class KoanOpenRemove
{
    /// <summary>The exposures of <paramref name="exposure"/> that are an open removal.</summary>
    public static IReadOnlyList<KoanExposure> Of(IEnumerable<KoanExposure> exposure) => exposure.Where(e => e.IsOpenRemove).ToArray();

    /// <summary>Warns once, naming each open removal in <paramref name="exposure"/>.</summary>
    /// <returns>The open removals found.</returns>
    public static IReadOnlyList<KoanExposure> Announce(IReadOnlyList<KoanExposure> exposure, ILogger? logger)
    {
        var open = Of(exposure);
        if (open.Count == 0) return open;

        logger?.LogWarning(
            "Open remove: any caller, anonymous included, can delete rows of {Entities}. Declare [Access(remove: ...)] on the Entity to narrow it. {Exposure}",
            string.Join(", ", open.Select(e => e.Entity).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)),
            string.Join("; ", open.Select(e => e.Line)));
        return open;
    }

    /// <summary>The exposure was not collected, so whether any removal is open is unknown. Warns once and says so.</summary>
    public static void AnnounceUncollected(ILogger? logger)
        => logger?.LogWarning(
            "Open remove: this host's exposure could not be collected, so whether any Entity's removal is open to any caller is unknown. " +
            "The startup facts report the composition failure.");
}

/// <summary>ARCH-0157 — announces open removals at start, once the composition has resolved what the host exposes.</summary>
internal sealed class KoanExposureStartCheck(KoanExposureRecord record, ILogger<KoanExposureStartCheck>? logger = null) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (record.Failed)
            KoanOpenRemove.AnnounceUncollected(logger);
        else
            KoanOpenRemove.Announce(record.Entries, logger);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
