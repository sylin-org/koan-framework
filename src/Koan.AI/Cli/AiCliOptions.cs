using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.AI.Cli;

/// <summary>
/// What every subscription CLI on a host shares, bound from <c>Koan:Ai:Cli</c>: the home directory its sign-in files
/// (<c>~/...</c> in a <see cref="CliProfile"/>) are read under. The host owns it, so two hosts in one process can read
/// two homes; a CLI child started for a home that is not the process's own receives it as its home variable.
/// </summary>
public sealed class AiCliOptions
{
    /// <summary>The configuration section these options bind from: <c>Koan:Ai:Cli</c>.</summary>
    public const string SectionPath = "Koan:Ai:Cli";

    /// <summary>The setting that names the home: <c>Koan:Ai:Cli:Home</c>.</summary>
    public const string HomeKey = SectionPath + ":" + nameof(Home);

    /// <summary>The home variable a vendor CLI reads on this platform: <c>USERPROFILE</c> on Windows, <c>HOME</c>
    /// elsewhere.</summary>
    public static string HomeVariable => OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME";

    /// <summary>The home the CLIs' sign-in files are read under (<c>Koan:Ai:Cli:Home</c>). When unset, the host's
    /// <see cref="HomeVariable"/> setting (the environment provider supplies it in a standard host), else the
    /// process's profile folder.</summary>
    public string? Home { get; set; }

    /// <summary>The process's own profile folder: the home a CLI child inherits when nothing names another.</summary>
    public static string ProcessHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The home <paramref name="configuration"/> names: <see cref="HomeKey"/>, else
    /// <see cref="HomeVariable"/>, else <see cref="ProcessHome"/>.</summary>
    public static string HomeFrom(IConfiguration? configuration)
        => First(configuration?[HomeKey]) ?? First(configuration?[HomeVariable]) ?? ProcessHome;

    /// <summary>The host's CLI home: its bound <see cref="Home"/>, else what its configuration names
    /// (<see cref="HomeFrom"/>).</summary>
    /// <param name="services">The host service provider (the <c>sp</c> of a registration lambda).</param>
    public static string Resolve(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return First(services.GetService<IOptions<AiCliOptions>>()?.Value.Home)
               ?? HomeFrom(services.GetService<IConfiguration>());
    }

    private static string? First(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
