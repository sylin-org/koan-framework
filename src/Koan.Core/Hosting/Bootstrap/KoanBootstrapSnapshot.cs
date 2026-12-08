using Koan.Core.Diagnostics;

namespace Koan.Core.Hosting.Bootstrap;

/// <summary>Host-owned handoff from pre-DI module activation into runtime explanation.</summary>
/// <param name="Registry">The registry summary the boot banner renders, MODULES-FAILED block included.</param>
/// <param name="Facts">The compose-time facts the runtime fact store projects.</param>
/// <param name="ManifestFailures">
/// The manifest-loader failures of the assembly closure this host was composed from; <see cref="KoanBootGate"/> refuses
/// to start the host on them unless the host's configuration allows a lenient boot.
/// </param>
internal sealed record KoanBootstrapSnapshot(
    RegistrySummarySnapshot Registry,
    IReadOnlyList<KoanFact> Facts,
    IReadOnlyList<ManifestLoaderFailure> ManifestFailures);
