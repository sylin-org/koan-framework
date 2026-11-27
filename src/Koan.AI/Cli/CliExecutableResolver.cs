using System.Text.RegularExpressions;

namespace Koan.AI.Cli;

/// <summary>
/// Resolved CLI executable invocation details, including any wrapper prefix arguments
/// (such as <c>node.exe</c> + npm JS entrypoint or <c>cmd.exe /d /c</c> fallback on Windows).
/// </summary>
public sealed record CliExecutableResolution(
    string ExecutablePath,
    IReadOnlyList<string> PrefixArguments,
    string ResolvedToolPath);

/// <summary>
/// Resolves AI CLI binaries (<c>codex</c>, <c>claude</c>, <c>gemini</c>, etc.) across <c>PATH</c>
/// and standard platform-specific user install directories.
/// </summary>
public static partial class CliExecutableResolver
{
    [GeneratedRegex(@"(?:%~dp0|%dp0%)[\\/]*(?:\.[\\/])?([^""\r\n]+?\.(?:js|mjs|cjs))", RegexOptions.IgnoreCase)]
    private static partial Regex NpmShimScriptRegex();

    public static CliExecutableResolution? Resolve(
        string toolName,
        IEnumerable<string>? additionalSearchDirectories = null)
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            return null;
        }

        var trimmed = toolName.Trim();
        var searchDirs = GetSearchDirectories(additionalSearchDirectories);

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

            return ResolveBundledTool(trimmed, searchDirs);
        }

        foreach (var dir in searchDirs)
        {
            var candidate = Path.Combine(dir, trimmed);
            if (File.Exists(candidate) && IsExecutableUnixFile(candidate))
            {
                return new CliExecutableResolution(Path.GetFullPath(candidate), [], Path.GetFullPath(candidate));
            }
        }

        return ResolveBundledTool(trimmed, searchDirs);
    }

    public static string? ResolvePath(
        string toolName,
        IEnumerable<string>? additionalSearchDirectories = null)
        => Resolve(toolName, additionalSearchDirectories)?.ResolvedToolPath;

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
            Timeout: timeout);
    }

    internal static IReadOnlyList<string> GetSearchDirectories(IEnumerable<string>? additionalSearchDirectories)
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

        if (additionalSearchDirectories is not null)
        {
            foreach (var dir in additionalSearchDirectories)
            {
                AddDir(dir);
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
                AddDir(Path.Combine(localAppData, "agy", "bin"));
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
            // Fall through to cmd.exe wrapper when shim cannot be read or parsed.
        }

        var comSpec = Environment.GetEnvironmentVariable("ComSpec");
        var cmdExe = !string.IsNullOrWhiteSpace(comSpec) && File.Exists(comSpec)
            ? comSpec
            : "cmd.exe";

        return new CliExecutableResolution(cmdExe, ["/d", "/c", cmdPath], cmdPath);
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

    private static CliExecutableResolution? ResolveBundledTool(
        string toolName,
        IReadOnlyList<string> searchDirs)
    {
        if (!string.Equals(toolName, "codex", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(toolName, "codex.exe", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        foreach (var dir in GetBundledCodexDirectories())
        {
            var candidate = OperatingSystem.IsWindows()
                ? Path.Combine(dir, "codex.exe")
                : Path.Combine(dir, "codex");

            try
            {
                if (File.Exists(candidate) && (OperatingSystem.IsWindows() || IsExecutableUnixFile(candidate)))
                {
                    return BuildResolutionForMatchedFile(Path.GetFullPath(candidate), searchDirs);
                }
            }
            catch
            {
                // Ignore inaccessible bundled locations (e.g. restricted WindowsApps directories).
            }
        }

        return null;
    }

    private static IEnumerable<string> GetBundledCodexDirectories()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        if (OperatingSystem.IsWindows())
        {
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                foreach (var dir in EnumerateExtensionSubdirs(Path.Combine(userProfile, ".vscode", "extensions"), "openai.chatgpt-*", "windows-*"))
                    yield return dir;
                foreach (var dir in EnumerateExtensionSubdirs(Path.Combine(userProfile, ".vscode-insiders", "extensions"), "openai.chatgpt-*", "windows-*"))
                    yield return dir;
            }

            foreach (var dir in EnumerateExtensionSubdirs(@"C:\Tools\VSCodeExtensions", "openai.chatgpt-*", "windows-*"))
                yield return dir;

            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                foreach (var dir in EnumerateDirectoriesSafe(Path.Combine(localAppData, "OpenAI", "Codex", "bin"), "*"))
                    yield return dir;
            }

            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrWhiteSpace(programFiles))
            {
                foreach (var appDir in EnumerateDirectoriesSafe(Path.Combine(programFiles, "WindowsApps"), "OpenAI.Codex_*"))
                {
                    yield return Path.Combine(appDir, "app", "resources");
                }
            }

            yield break;
        }

        yield return "/Applications/Codex.app/Contents/Resources";

        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            var vsCodeExt = Path.Combine(userProfile, ".vscode", "extensions");
            var platformPattern = OperatingSystem.IsMacOS() ? "macos-*" : "linux-*";
            foreach (var dir in EnumerateExtensionSubdirs(vsCodeExt, "openai.chatgpt-*", platformPattern))
                yield return dir;
        }
    }

    private static IEnumerable<string> EnumerateExtensionSubdirs(
        string extensionsRoot,
        string packagePattern,
        string platformPattern)
    {
        foreach (var pkgDir in EnumerateDirectoriesSafe(extensionsRoot, packagePattern))
        {
            var binRoot = Path.Combine(pkgDir, "bin");
            foreach (var platformDir in EnumerateDirectoriesSafe(binRoot, platformPattern))
            {
                yield return platformDir;
            }
        }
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
