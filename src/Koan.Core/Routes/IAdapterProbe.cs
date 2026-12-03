namespace Koan.Core.Routes;

/// <summary>
/// The one question every adapter with something to reach answers the same way (ARCH-0151, the Probe mandate in core
/// layer 3): can this route serve right now, and if not, why. The same call serves discovery, the reach tier and health.
/// </summary>
/// <remarks>
/// <see cref="Probe"/> returns a result and never throws: a failure is an answer with a reason, a message and a
/// correction. The caller bounds it with a timeout through <see cref="ProbeResult.Within"/>; the token it receives is
/// cancelled when that time is up, and the probe answers <see cref="Failures.AdapterReason.Unreachable"/> then.
/// </remarks>
public interface IAdapterProbe
{
    /// <summary>Asks <paramref name="route"/> whether it can serve.</summary>
    /// <param name="route">The address, connection string or path the adapter reaches.</param>
    /// <param name="ct">Cancelled when the time the caller gave is up, or when the caller stops waiting.</param>
    ValueTask<ProbeResult> Probe(string route, CancellationToken ct);
}
