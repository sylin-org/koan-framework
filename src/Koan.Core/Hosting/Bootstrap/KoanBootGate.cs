using Koan.Core.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace Koan.Core.Hosting.Bootstrap;

/// <summary>
/// Decides, per host and from that host's configuration, whether a host composed from an assembly closure with
/// manifest-loader failures may start. The failures are process facts carried on the closure; the decision is the
/// host's: <c>Koan:Boot:Lenient</c> (alias <c>KOAN_BOOT_LENIENT</c>) admits a degraded boot that reports the failures
/// in the MODULES-FAILED block, and otherwise the host refuses to start with a <see cref="KoanBootException"/>.
/// </summary>
internal static class KoanBootGate
{
    public const string LenientKey = ConfigurationConstants.Boot.Lenient;
    public const string LenientAlias = ConfigurationConstants.Boot.LenientAlias;

    /// <summary>True when the host configuration admits a degraded boot.</summary>
    public static bool IsLenient(IConfiguration? configuration)
    {
        if (configuration is null) return false;
        var value = configuration[LenientKey] ?? configuration[LenientAlias];
        if (value is null) return false;
        value = value.Trim();
        return value == "1" || bool.TryParse(value, out var lenient) && lenient;
    }

    /// <summary>Throws the first recorded manifest-loader failure unless the host configuration is lenient.</summary>
    public static void Admit(KoanBootstrapSnapshot? bootstrap, IConfiguration? configuration)
    {
        if (bootstrap is not { ManifestFailures.Count: > 0 } || IsLenient(configuration)) return;
        throw bootstrap.ManifestFailures[0].ToException();
    }
}
