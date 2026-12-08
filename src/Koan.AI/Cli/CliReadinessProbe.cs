using Koan.Core.Failures;
using Koan.Core.Routes;

namespace Koan.AI.Cli;

/// <summary>
/// Whether a CLI can serve, with no model call. <see cref="Check"/> reads only what the machine shows, for compose
/// (Ai§7): the executable resolves and one of the auth indicators its adapter declares (<see cref="CliProfile"/>) is
/// present. <see cref="Probe"/> is the same answer confirmed at reach: the executable also answers <c>--version</c>.
/// Signed in is decided here only, by those indicators: a key configured for the adapter never signs a CLI in. It knows
/// no vendor and answers with a reason; it never throws.
/// </summary>
public static class CliReadinessProbe
{
    /// <summary>Whether <paramref name="executable"/> resolves and is signed in, from the files alone: it starts no
    /// process.</summary>
    /// <param name="executable">The route: an executable name or path.</param>
    /// <param name="profile">Where the vendor installs it and what shows it is signed in.</param>
    /// <param name="home">The home its sign-in files are read under (<see cref="AiCliOptions.Home"/>).</param>
    public static ProbeResult Check(string executable, CliProfile profile, string home)
    {
        ArgumentNullException.ThrowIfNull(profile);
        try
        {
            if (CliExecutableResolver.Resolve(executable, profile.SearchDirectories, home) is null) return NotInstalled(executable);
            return SignedIn(profile, home) ? ProbeResult.Reached($"'{executable}' is installed and signed in.") : NotSignedIn(executable);
        }
        catch (Exception error)
        {
            return ProbeResult.From(error, $"Check that '{executable}' is readable from this host.");
        }
    }

    /// <summary>The probe answer for the executable <paramref name="executable"/>.</summary>
    /// <param name="runner">Runs <c>--version</c>.</param>
    /// <param name="executable">The route: an executable name or path.</param>
    /// <param name="profile">Where the vendor installs it and what shows it is signed in.</param>
    /// <param name="childEnvironment">The environment the adapter passes the child, passed to <c>--version</c> too.
    /// It does not sign the CLI in: a configured key is a credential the node holds, never an auth indicator.</param>
    /// <param name="home">The home its sign-in files are read under (<see cref="AiCliOptions.Home"/>).</param>
    /// <param name="ct">The deadline; when it passes, the answer is <see cref="AdapterReason.Unreachable"/>.</param>
    public static async ValueTask<ProbeResult> Probe(
        ICliProcessRunner runner,
        string executable,
        CliProfile profile,
        IReadOnlyDictionary<string, string?>? childEnvironment,
        string home,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(profile);
        try
        {
            var resolution = CliExecutableResolver.Resolve(executable, profile.SearchDirectories, home);
            if (resolution is null) return NotInstalled(executable);

            var request = CliExecutableResolver.BuildRequest(resolution, ["--version"], Path.GetTempPath(), environmentVariables: childEnvironment);
            string version;
            CliExit exit;
            await using (var process = await runner.Start(request, ct).ConfigureAwait(false))
            {
                version = (await process.ReadOutput(ct).ConfigureAwait(false))
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault() ?? "";
                exit = await process.Exit(ct).ConfigureAwait(false);
            }

            if (!exit.Succeeded)
            {
                return ProbeResult.Failed(AdapterReason.Unreachable,
                    $"'{executable}' did not answer --version (exit {exit.Code}){(exit.Error is { } error ? $": {error}" : ".")}",
                    $"Check that '{executable}' runs from this host.");
            }

            if (!SignedIn(profile, home)) return NotSignedIn(executable);

            return ProbeResult.Reached(version.Length > 0
                ? $"'{executable}' {version} is installed and signed in."
                : $"'{executable}' is installed and signed in.");
        }
        catch (Exception error)
        {
            return ProbeResult.From(error, $"Check that '{executable}' runs from this host.");
        }
    }

    private static ProbeResult NotInstalled(string executable)
        => ProbeResult.Failed(AdapterReason.NotInstalled,
            $"'{executable}' was not found on PATH or where its installer puts it.",
            $"Install '{executable}' and put it on PATH, or configure the vendor's API key for its cloud source.");

    private static ProbeResult NotSignedIn(string executable)
        => ProbeResult.Failed(AdapterReason.Unauthenticated,
            $"'{executable}' is installed but not signed in.",
            $"Sign in with '{executable}', or configure the vendor's API key for its cloud source.");

    // The one signed-in rule: an auth file present under the home. A key in the environment is a credential, never a
    // sign-in. A profile that declares no auth file needs no sign-in.
    private static bool SignedIn(CliProfile profile, string home)
    {
        if (profile.AuthFiles.Count == 0)
        {
            return true;
        }

        return profile.AuthFiles
            .Select(file => CliExecutableResolver.ExpandPath(file, home))
            .Any(static path => path is not null && (File.Exists(path) || Directory.Exists(path)));
    }
}
