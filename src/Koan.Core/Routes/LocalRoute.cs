namespace Koan.Core.Routes;

/// <summary>
/// A route on this machine (ARCH-0151, core layer 5.4): a file or directory, or a named in-memory store. A path is a
/// route like an address: it is resolved once, here, and everything placed under it stays under it.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><see cref="Of"/> applies the default: nothing configured, or <c>auto</c>, is <c>.koan/{default}</c> under the
/// base directory (the process working directory unless one is given). A configured relative path resolves against the
/// same base; an absolute one is taken as written.</item>
/// <item><see cref="Combine"/> places a file or directory under the route and refuses one that would leave it.</item>
/// <item><see cref="InMemory"/> names a store that lives in memory; it has no path, and lives as long as whatever the
/// route holder keeps open for it.</item>
/// </list>
/// </remarks>
public sealed class LocalRoute : IEquatable<LocalRoute>
{
    /// <summary>The directory every default local route lives under.</summary>
    public const string DefaultRoot = ".koan";

    private const string Automatic = "auto";
    private const string MemoryPrefix = "memory:";

    private LocalRoute(string value, bool inMemory)
    {
        Path = value;
        IsInMemory = inMemory;
    }

    /// <summary>The full path, or for an in-memory route its name.</summary>
    public string Path { get; }

    /// <summary>Whether the route names an in-memory store rather than a path.</summary>
    public bool IsInMemory { get; }

    /// <summary>
    /// Resolves the configured path, or the default <c>.koan/<paramref name="defaultPath"/></c> when nothing (or
    /// <c>auto</c>) is configured.
    /// </summary>
    /// <param name="configured">The configured path; null, blank or <c>auto</c> takes the default.</param>
    /// <param name="defaultPath">Where under <see cref="DefaultRoot"/> the route lives by default, such as
    /// <c>storage</c> or <c>cache/cache.db</c>. It must stay under that directory.</param>
    /// <param name="baseDirectory">What relative paths resolve against; the working directory when null.</param>
    /// <exception cref="ArgumentException"><paramref name="defaultPath"/> is rooted or leaves <see cref="DefaultRoot"/>.</exception>
    public static LocalRoute Of(string? configured, string defaultPath, string? baseDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultPath);
        var root = System.IO.Path.GetFullPath(baseDirectory ?? Environment.CurrentDirectory);
        if (!string.IsNullOrWhiteSpace(configured) &&
            !string.Equals(configured.Trim(), Automatic, StringComparison.OrdinalIgnoreCase))
        {
            return new LocalRoute(System.IO.Path.GetFullPath(configured.Trim(), root), inMemory: false);
        }

        var koan = new LocalRoute(System.IO.Path.Combine(root, DefaultRoot), inMemory: false);
        if (System.IO.Path.IsPathRooted(defaultPath) || !koan.Contains(System.IO.Path.GetFullPath(defaultPath, koan.Path)))
            throw new ArgumentException(
                $"The default local route '{defaultPath}' must be a relative path under '{DefaultRoot}'.", nameof(defaultPath));
        return new LocalRoute(System.IO.Path.GetFullPath(defaultPath, koan.Path), inMemory: false);
    }

    /// <summary>A store that lives in memory under <paramref name="name"/>.</summary>
    /// <param name="name">The name that shares one store between everything that opens it.</param>
    public static LocalRoute InMemory(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new LocalRoute(name.Trim(), inMemory: true);
    }

    /// <summary>
    /// The full path of a file or directory under this route. Each segment is a relative part (a container, a key);
    /// a result outside the route is refused.
    /// </summary>
    /// <exception cref="InvalidOperationException">The route is in memory, or the result would leave it.</exception>
    public string Combine(params ReadOnlySpan<string?> segments)
    {
        if (IsInMemory)
            throw new InvalidOperationException(
                $"The in-memory route '{Path}' has no directory. Configure a file path for this store to place files under it.");

        var path = Path;
        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment)) continue;
            path = System.IO.Path.Combine(path, segment);
        }

        var full = System.IO.Path.GetFullPath(path);
        if (!Contains(full))
            throw new InvalidOperationException(
                $"The path '{string.Join('/', segments.ToArray())}' leaves the local route '{Path}'. " +
                "Use names without '..' or a rooted path so that what is stored stays under its route.");
        return full;
    }

    /// <summary>The route's directory, created when absent. For a file route, its parent directory.</summary>
    /// <param name="isFile">Whether the route names a file rather than a directory.</param>
    public string EnsureDirectory(bool isFile = false)
    {
        if (IsInMemory)
            throw new InvalidOperationException($"The in-memory route '{Path}' has no directory.");
        var directory = isFile ? System.IO.Path.GetDirectoryName(Path)! : Path;
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <inheritdoc />
    public bool Equals(LocalRoute? other)
        => other is not null && IsInMemory == other.IsInMemory && string.Equals(Path, other.Path, Comparison);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as LocalRoute);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(IsInMemory, Path.GetHashCode(Comparison));

    /// <summary>The path, or <c>memory:{name}</c>; a route holder's key.</summary>
    public override string ToString() => IsInMemory ? MemoryPrefix + Path : Path;

    private static StringComparison Comparison
        => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private bool Contains(string full)
    {
        var relative = System.IO.Path.GetRelativePath(Path, full);
        return !(System.IO.Path.IsPathRooted(relative)
                 || relative.Equals("..", StringComparison.Ordinal)
                 || relative.StartsWith(".." + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal)
                 || relative.StartsWith(".." + System.IO.Path.AltDirectorySeparatorChar, StringComparison.Ordinal));
    }
}
