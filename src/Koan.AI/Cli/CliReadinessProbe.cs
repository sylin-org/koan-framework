namespace Koan.AI.Cli;

/// <summary>
/// Readiness state of a local AI CLI tool discovered at startup.
/// </summary>
public enum CliReadinessState
{
    Functional,
    Unauthenticated,
    NotInstalled
}

/// <summary>
/// Zero-token startup readiness report for an AI CLI tool.
/// </summary>
public sealed record CliReadinessResult(
    CliReadinessState State,
    string? ExecutablePath,
    string? Version,
    string? Detail = null);

/// <summary>
/// Performs zero-token readiness probing for local AI CLIs (executable resolution, <c>--version</c>,
/// and local credential file / environment variable presence).
/// </summary>
public sealed class CliReadinessProbe
{
    private static readonly TimeSpan DefaultVersionTimeout = TimeSpan.FromMilliseconds(2500);
    private readonly ICliProcessRunner _runner;

    public CliReadinessProbe(ICliProcessRunner? runner = null)
    {
        _runner = runner ?? SystemCliProcessRunner.Instance;
    }

    public async Task<CliReadinessResult> ProbeAsync(
        string toolName,
        IReadOnlyList<string>? authIndicatorPaths = null,
        IReadOnlyList<string>? authEnvVars = null,
        bool checkVersion = true,
        TimeSpan? versionTimeout = null,
        IEnumerable<string>? additionalSearchDirectories = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);

        var resolution = CliExecutableResolver.Resolve(toolName, additionalSearchDirectories);
        if (resolution is null)
        {
            return new CliReadinessResult(
                CliReadinessState.NotInstalled,
                ExecutablePath: null,
                Version: null,
                Detail: $"CLI executable '{toolName}' was not found on PATH or standard user locations.");
        }

        var (effectivePaths, effectiveEnvVars) = ResolveAuthIndicators(toolName, authIndicatorPaths, authEnvVars);
        var authenticated = IsAuthenticated(effectivePaths, effectiveEnvVars);

        string? version = null;
        string? versionDetail = null;
        if (checkVersion)
        {
            (version, versionDetail) = await TryReadVersionAsync(
                resolution,
                versionTimeout ?? DefaultVersionTimeout,
                ct).ConfigureAwait(false);
        }

        if (!authenticated)
        {
            return new CliReadinessResult(
                CliReadinessState.Unauthenticated,
                ExecutablePath: resolution.ResolvedToolPath,
                Version: version,
                Detail: versionDetail ?? $"No local authentication credentials found for '{toolName}'.");
        }

        return new CliReadinessResult(
            CliReadinessState.Functional,
            ExecutablePath: resolution.ResolvedToolPath,
            Version: version,
            Detail: versionDetail);
    }

    private async Task<(string? Version, string? Detail)> TryReadVersionAsync(
        CliExecutableResolution resolution,
        TimeSpan timeout,
        CancellationToken ct)
    {
        try
        {
            var request = CliExecutableResolver.BuildRequest(
                resolution,
                ["--version"],
                Path.GetTempPath(),
                timeout: timeout);

            var result = await _runner.Run(request, ct).ConfigureAwait(false);
            var raw = !string.IsNullOrWhiteSpace(result.StandardOutput)
                ? result.StandardOutput
                : result.StandardError;

            if (result.ExitCode == 0 && !string.IsNullOrWhiteSpace(raw))
            {
                var firstLine = raw
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault();
                return (firstLine, null);
            }

            return (null, $"Version check exited with code {result.ExitCode}.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    private static (IReadOnlyList<string> Paths, IReadOnlyList<string> EnvVars) ResolveAuthIndicators(
        string toolName,
        IReadOnlyList<string>? authIndicatorPaths,
        IReadOnlyList<string>? authEnvVars)
    {
        if (authIndicatorPaths is not null || authEnvVars is not null)
        {
            return (authIndicatorPaths ?? [], authEnvVars ?? []);
        }

        return toolName.Trim().ToLowerInvariant() switch
        {
            "claude" => (["~/.claude/.credentials.json", "~/.claude.json"], ["ANTHROPIC_API_KEY"]),
            "codex" => (["~/.codex/auth.json"], ["OPENAI_API_KEY"]),
            "gemini" => (["~/.gemini/oauth_creds.json", "~/.gemini/google_accounts.json"], ["GEMINI_API_KEY", "GOOGLE_API_KEY"]),
            _ => ([], [])
        };
    }

    private static bool IsAuthenticated(
        IReadOnlyList<string> authIndicatorPaths,
        IReadOnlyList<string> authEnvVars)
    {
        if (authIndicatorPaths.Count == 0 && authEnvVars.Count == 0)
        {
            return true;
        }

        foreach (var envVar in authEnvVars)
        {
            if (!string.IsNullOrWhiteSpace(envVar) &&
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(envVar.Trim())))
            {
                return true;
            }
        }

        foreach (var rawPath in authIndicatorPaths)
        {
            var expanded = ExpandPath(rawPath);
            if (!string.IsNullOrWhiteSpace(expanded) && (File.Exists(expanded) || Directory.Exists(expanded)))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ExpandPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.Trim();
        if (trimmed.StartsWith("~/", StringComparison.Ordinal) ||
            trimmed.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
            {
                var relative = trimmed[2..]
                    .Replace('/', Path.DirectorySeparatorChar)
                    .Replace('\\', Path.DirectorySeparatorChar);
                return Path.Combine(home, relative);
            }
        }

        return Environment.ExpandEnvironmentVariables(trimmed);
    }
}
