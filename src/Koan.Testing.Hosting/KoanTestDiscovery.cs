using System.Collections.Generic;
using CoreConstants = Koan.Core.Infrastructure.Constants;

namespace Koan.Testing.Integration;

/// <summary>
/// Automatic service discovery in a test host. Every test host is hermetic: it sets core's one discovery switch
/// (<c>Koan:Discovery:DisableAutomatic</c>) so nothing probes the machine the suite runs on. A spec that tests discovery
/// opts in with <see cref="Enabled"/> in its settings.
/// </summary>
public static class KoanTestDiscovery
{
    /// <summary>Core's discovery switch.</summary>
    public const string Key = CoreConstants.Configuration.Discovery.DisableAutomatic;

    /// <summary>The test hosts' default: discovery is off.</summary>
    public const string Off = "true";

    /// <summary>The setting that lets a test host discover, as an application does.</summary>
    public static KeyValuePair<string, string?> Enabled { get; } = new(Key, "false");
}
