using System.Collections.Generic;
using Koan.Core.Hosting.Workers;

namespace Koan.Testing.Integration;

/// <summary>
/// Periodic workers in a test host. Every test host holds them (core's one worker switch,
/// <c>Koan:BackgroundServices:Enabled</c>), so no sweep, purge, refresh or job loop races a spec. A spec that needs a
/// worker running opts in with <see cref="Enabled"/> in its settings, or <c>KoanIntegrationHost.Builder.WithWorkers()</c>.
/// </summary>
public static class KoanTestWorkers
{
    /// <summary>Core's worker switch.</summary>
    public const string Key = KoanWorkersOptions.EnabledKey;

    /// <summary>The test hosts' default: workers are held.</summary>
    public const string Off = "false";

    /// <summary>The setting that runs a test host's workers, as an application does.</summary>
    public static KeyValuePair<string, string?> Enabled { get; } = new(Key, "true");
}
