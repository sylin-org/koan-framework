using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Koan.Core.Failures;
using Koan.Core.Routes;
using Xunit;

namespace Koan.Testing;

/// <summary>
/// The <c>ProbeContract</c> spec of the core adapter layer (ARCH-0151, core layer 9): asked about an address where
/// nothing listens, a probe answers <see cref="AdapterReason.Unreachable"/> within the time it was given, and does not
/// throw. It proves an outcome on a running probe; the core conformance class holds it as a test method.
/// </summary>
public static class ProbeContract
{
    /// <summary>How long the contract gives a probe.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    // Time for the probe to return after its token is cancelled.
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);

    /// <summary>A loopback port nothing listens on: bound by the operating system, then released.</summary>
    public static int ClosedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>Asserts the contract on <paramref name="probe"/> for <paramref name="unreachableRoute"/>.</summary>
    /// <param name="probe">The adapter's probe.</param>
    /// <param name="unreachableRoute">The adapter's own route form, pointing at <see cref="ClosedPort"/> on loopback.</param>
    public static async Task Holds(IAdapterProbe probe, string unreachableRoute)
    {
        ArgumentNullException.ThrowIfNull(probe);
        using var deadline = new CancellationTokenSource(Timeout);
        var clock = Stopwatch.StartNew();
        ProbeResult result;
        try
        {
            result = await probe.Probe(unreachableRoute, deadline.Token);
        }
        catch (Exception error)
        {
            Assert.Fail($"{probe.GetType().Name}.Probe threw {error.GetType().Name} for an unreachable route; a probe answers with a reason and never throws. {error.Message}");
            return;
        }

        clock.Stop();
        Assert.True(clock.Elapsed <= Timeout + Settle,
            $"{probe.GetType().Name}.Probe took {clock.Elapsed.TotalSeconds:0.0} s for an unreachable route; it was given {Timeout.TotalSeconds:0} s.");
        Assert.NotNull(result);
        Assert.Equal(AdapterReason.Unreachable, result.Reason);
        Assert.False(string.IsNullOrWhiteSpace(result.Correction), $"{probe.GetType().Name} answered without a correction.");
    }
}
