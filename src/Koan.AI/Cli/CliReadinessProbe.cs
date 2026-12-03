using Koan.Core.Failures;
using Koan.Core.Routes;

namespace Koan.AI.Cli;

/// <summary>
/// Whether a CLI can serve, with no model call (Ai§7 Reach): its executable resolves, it answers <c>--version</c>, and
/// one of the auth indicators its adapter declares (<see cref="CliProfile"/>) is present. It knows no vendor, takes its
/// deadline from the token it is given, and answers with a reason; it never throws.
/// </summary>
public static class CliReadinessProbe
{
    /// <summary>The probe answer for the executable <paramref name="executable"/>.</summary>
    /// <param name="runner">Runs <c>--version</c>.</param>
    /// <param name="executable">The route: an executable name or path.</param>
    /// <param name="profile">Where the vendor installs it and what shows it is signed in.</param>
    /// <param name="childEnvironment">The environment the adapter passes the child; an auth variable set there signs
    /// the CLI in as one in this process's environment does.</param>
    /// <param name="ct">The deadline; when it passes, the answer is <see cref="AdapterReason.Unreachable"/>.</param>
    public static async ValueTask<ProbeResult> Probe(
        ICliProcessRunner runner,
        string executable,
        CliProfile profile,
        IReadOnlyDictionary<string, string?>? childEnvironment,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(profile);
        try
        {
            var resolution = CliExecutableResolver.Resolve(executable, profile.SearchDirectories);
            if (resolution is null)
            {
                return ProbeResult.Failed(AdapterReason.NotInstalled,
                    $"'{executable}' was not found on PATH or where its installer puts it.",
                    $"Install '{executable}' and put it on PATH, or configure the vendor's API key for its cloud source.");
            }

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

            if (!SignedIn(profile, childEnvironment))
            {
                return ProbeResult.Failed(AdapterReason.Unauthenticated,
                    $"'{executable}' is installed but not signed in.",
                    $"Sign in with '{executable}', or configure the vendor's API key.");
            }

            return ProbeResult.Reached(version.Length > 0
                ? $"'{executable}' {version} is installed and signed in."
                : $"'{executable}' is installed and signed in.");
        }
        catch (Exception error)
        {
            return ProbeResult.From(error, $"Check that '{executable}' runs from this host.");
        }
    }

    private static bool SignedIn(CliProfile profile, IReadOnlyDictionary<string, string?>? childEnvironment)
    {
        if (profile.AuthFiles.Count == 0 && profile.AuthVariables.Count == 0)
        {
            return true;
        }

        foreach (var variable in profile.AuthVariables)
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable)) ||
                (childEnvironment?.TryGetValue(variable, out var passed) == true && !string.IsNullOrWhiteSpace(passed)))
            {
                return true;
            }
        }

        return profile.AuthFiles
            .Select(CliExecutableResolver.ExpandPath)
            .Any(static path => path is not null && (File.Exists(path) || Directory.Exists(path)));
    }
}
