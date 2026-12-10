using System.Text.RegularExpressions;

namespace Koan.AI.Cli;

/// <summary>
/// Resolved CLI executable invocation details, including any wrapper prefix arguments
/// (such as <c>node.exe</c> + npm JS entrypoint on Windows).
/// </summary>
public sealed record CliExecutableResolution(
    string ExecutablePath,
    IReadOnlyList<string> PrefixArguments,
    string ResolvedToolPath);

/// <summary>
/// Resolves a CLI executable across <c>PATH</c>, the usual user install directories, and then the install directories
/// its adapter declares (<see cref="CliProfile.SearchDirectories"/>). It knows no vendor.
/// </summary>
public static partial class CliExecutableResolver
{
    [GeneratedRegex(@"(?:%~dp0|%dp0%)[\\/]*(?:\.[\\/])?([^""\r\n]+?\.(?:js|mjs|cjs))", RegexOptions.IgnoreCase)]
    private static partial Regex NpmShimScriptRegex();

    /// <summary>The executable <paramref name="toolName"/> names: a path, or a name looked up on <c>PATH</c> and the
    /// usual user directories, then in <paramref name="installDirectories"/>; null when none is found.</summary>
    /// <param name="toolName">A name or a path.</param>
    /// <param name="installDirectories">The adapter's declared install directories (<see cref="CliProfile.SearchDirectories"/>).</param>
    /// <param name="home">The home a leading <c>~</c> in an install directory stands for (<see cref="AiCliOptions.Home"/>).</param>
    public static CliExecutableResolution? Resolve(
        string toolName,
        IEnumerable<string>? installDirectories,
        string home)
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            return null;
        }

        var trimmed = toolName.Trim();
        var searchDirs = GetSearchDirectories();

        if (ContainsDirectorySeparator(trimmed))
        {
            if (File.Exists(trimmed))
            {
                var fullPath = Path.GetFullPath(trimmed);
                return BuildResolutionForMatchedFile(fullPath, searchDirs);
            }

            if (OperatingSystem.IsWindows() && !Path.HasExtension(trimmed))
            {
                foreach (var ext in new[] { ".exe", ".cmd", ".bat" })
                {
                    var withExt = trimmed + ext;
                    if (File.Exists(withExt))
                    {
                        return BuildResolutionForMatchedFile(Path.GetFullPath(withExt), searchDirs);
                    }
                }
            }

            return null;
        }

        if (OperatingSystem.IsWindows())
        {
            // Check native .exe binaries first across all search directories before falling back to .cmd/.bat shims.
            var hasExt = Path.HasExtension(trimmed);
            var exeName = hasExt ? trimmed : trimmed + ".exe";
            foreach (var dir in searchDirs)
            {
                var candidate = Path.Combine(dir, exeName);
                if (File.Exists(candidate))
                {
                    return BuildResolutionForMatchedFile(Path.GetFullPath(candidate), searchDirs);
                }
            }

            if (!hasExt)
            {
                foreach (var ext in new[] { ".cmd", ".bat" })
                {
                    var shimName = trimmed + ext;
                    foreach (var dir in searchDirs)
                    {
                        var candidate = Path.Combine(dir, shimName);
                        if (File.Exists(candidate))
                        {
                            return BuildResolutionForMatchedFile(Path.GetFullPath(candidate), searchDirs);
                        }
                    }
                }
            }

            return ResolveInstalled(trimmed, installDirectories, home, searchDirs);
        }

        foreach (var dir in searchDirs)
        {
            var candidate = Path.Combine(dir, trimmed);
            if (File.Exists(candidate) && IsExecutableUnixFile(candidate))
            {
                return new CliExecutableResolution(Path.GetFullPath(candidate), [], Path.GetFullPath(candidate));
            }
        }

        return ResolveInstalled(trimmed, installDirectories, home, searchDirs);
    }

    /// <summary>The request that runs <paramref name="resolution"/> with <paramref name="arguments"/>: the child starts with
    /// the environment the CLI sub-layer declares (<see cref="CliAdapterBase.DeclaredEnvironment"/>), with
    /// <paramref name="environmentVariables"/>, the run's secrets and its home, laid over it (AI-0050).</summary>
    public static CliProcessRequest BuildRequest(
        CliExecutableResolution resolution,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        string? standardInput = null,
        IReadOnlyDictionary<string, string?>? environmentVariables = null,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentNullException.ThrowIfNull(arguments);

        var combinedArgs = resolution.PrefixArguments.Count == 0
            ? arguments
            : [.. resolution.PrefixArguments, .. arguments];

        return new CliProcessRequest(
            FileName: resolution.ExecutablePath,
            Arguments: combinedArgs,
            WorkingDirectory: workingDirectory,
            StandardInput: standardInput,
            EnvironmentVariables: environmentVariables,
            Timeout: timeout,
            DeclaredEnvironment: CliAdapterBase.DeclaredEnvironment(Environment.GetEnvironmentVariable));
    }

    private static IReadOnlyList<string> GetSearchDirectories()
    {
        var seen = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var dirs = new List<string>();

        void AddDir(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var trimmed = path.Trim().Trim('"');
            if (trimmed.Length == 0 || !Directory.Exists(trimmed))
            {
                return;
            }

            if (seen.Add(trimmed))
            {
                dirs.Add(trimmed);
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                AddDir(segment);
            }
        }

        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrWhiteSpace(appData))
            {
                AddDir(Path.Combine(appData, "npm"));
            }

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                AddDir(Path.Combine(localAppData, "Programs"));
            }

            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                AddDir(Path.Combine(userProfile, ".local", "bin"));
            }
        }
        else
        {
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                AddDir(Path.Combine(userProfile, ".local", "bin"));
            }

            AddDir("/opt/homebrew/bin");
            AddDir("/usr/local/bin");
        }

        return dirs;
    }

    private static CliExecutableResolution BuildResolutionForMatchedFile(
        string fullPath,
        IReadOnlyList<string> searchDirs)
    {
        if (OperatingSystem.IsWindows() &&
            (fullPath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
             fullPath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)))
        {
            return ResolveWindowsCmdShim(fullPath, searchDirs);
        }

        return new CliExecutableResolution(fullPath, [], fullPath);
    }

    private static CliExecutableResolution ResolveWindowsCmdShim(
        string cmdPath,
        IReadOnlyList<string> searchDirs)
    {
        try
        {
            var cmdDir = Path.GetDirectoryName(cmdPath);
            if (!string.IsNullOrWhiteSpace(cmdDir))
            {
                var content = File.ReadAllText(cmdPath);
                var match = NpmShimScriptRegex().Match(content);
                if (match.Success)
                {
                    var relativeScript = match.Groups[1].Value
                        .Replace('/', Path.DirectorySeparatorChar)
                        .Replace('\\', Path.DirectorySeparatorChar);
                    var scriptPath = Path.GetFullPath(Path.Combine(cmdDir, relativeScript));

                    if (File.Exists(scriptPath))
                    {
                        var nodeExe = FindNodeExecutable(cmdDir, searchDirs);
                        if (!string.IsNullOrWhiteSpace(nodeExe))
                        {
                            return new CliExecutableResolution(nodeExe, [scriptPath], cmdPath);
                        }
                    }
                }
            }
        }
        catch
        {
            // A shim that cannot be read or parsed is refused below.
        }

        // A shim that does not parse into a node entry point is refused: cmd.exe would read the argv (a prompt, a model
        // name) as command text, which the ArgumentList quoting does not protect against.
        throw new InvalidOperationException(
            $"The CLI shim '{cmdPath}' is a batch file that does not launch node directly, and a batch file is never run through cmd.exe here. Install the CLI's native executable, or the npm package whose shim names its script, and put it on PATH.");
    }

    private static string? FindNodeExecutable(string cmdDir, IReadOnlyList<string> searchDirs)
    {
        var bundled = Path.Combine(cmdDir, "node.exe");
        if (File.Exists(bundled))
        {
            return Path.GetFullPath(bundled);
        }

        foreach (var dir in searchDirs)
        {
            var candidate = Path.Combine(dir, "node.exe");
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            var defaultNode = Path.Combine(programFiles, "nodejs", "node.exe");
            if (File.Exists(defaultNode))
            {
                return Path.GetFullPath(defaultNode);
            }
        }

        return null;
    }

    // The adapter's declared install directories, searched last: the executable by its own name (with .exe on Windows).
    private static CliExecutableResolution? ResolveInstalled(
        string toolName,
        IEnumerable<string>? installDirectories,
        string home,
        IReadOnlyList<string> searchDirs)
    {
        if (installDirectories is null)
        {
            return null;
        }

        var fileName = OperatingSystem.IsWindows() && !Path.HasExtension(toolName) ? toolName + ".exe" : toolName;
        foreach (var dir in installDirectories.SelectMany(declared => Expand(declared, home)))
        {
            var candidate = Path.Combine(dir, fileName);
            try
            {
                if (File.Exists(candidate) && IsExecutableUnixFile(candidate))
                {
                    return BuildResolutionForMatchedFile(Path.GetFullPath(candidate), searchDirs);
                }
            }
            catch
            {
                // Ignore inaccessible install locations (for example restricted WindowsApps directories).
            }
        }

        return null;
    }

    /// <summary>The directories a declared path stands for: <c>~</c> as <paramref name="home"/> and environment
    /// variables expanded, and each <c>*</c> segment matched against existing directories, newest name first.</summary>
    internal static IEnumerable<string> Expand(string? declared, string home)
    {
        if (ExpandPath(declared, home) is not { } path)
        {
            return [];
        }

        var segments = path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
        IEnumerable<string> roots = [path.StartsWith(Path.DirectorySeparatorChar) || path.StartsWith(Path.AltDirectorySeparatorChar)
            ? Path.DirectorySeparatorChar.ToString()
            : segments[0] + Path.DirectorySeparatorChar];
        foreach (var segment in segments.Skip(1).Where(static s => s.Length > 0))
        {
            roots = segment.Contains('*')
                ? roots.SelectMany(root => EnumerateDirectoriesSafe(root, segment)).ToArray()
                : roots.Select(root => Path.Combine(root, segment)).ToArray();
        }

        return roots.Where(Directory.Exists);
    }

    /// <summary><paramref name="path"/> with a leading <c>~</c> as <paramref name="home"/> and environment variables
    /// expanded; null when blank. The home is the host's (<see cref="AiCliOptions.Home"/>), the one its CLI children
    /// are started with.</summary>
    internal static string? ExpandPath(string? path, string home)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.Trim();
        if (trimmed.StartsWith("~/", StringComparison.Ordinal) || trimmed.StartsWith("~\\", StringComparison.Ordinal))
        {
            if (!string.IsNullOrWhiteSpace(home))
            {
                trimmed = Path.Combine(home, trimmed[2..]);
            }
        }

        return Environment.ExpandEnvironmentVariables(trimmed)
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);
    }

    private static string[] EnumerateDirectoriesSafe(string root, string pattern)
    {
        try
        {
            if (!Directory.Exists(root))
            {
                return [];
            }

            return Directory.GetDirectories(root, pattern)
                .OrderByDescending(static d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(static d => Directory.GetLastWriteTimeUtc(d))
                .ToArray();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return [];
        }
    }

    private static bool ContainsDirectorySeparator(string path)
        => path.Contains(Path.DirectorySeparatorChar) || path.Contains(Path.AltDirectorySeparatorChar);

    private static bool IsExecutableUnixFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch
        {
            return File.Exists(path);
        }
    }
}
