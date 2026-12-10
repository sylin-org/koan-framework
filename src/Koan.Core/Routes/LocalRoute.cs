using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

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
/// <item>What Koan emits is lower case (<see cref="Spell"/>): the default location and every segment placed under a
/// route. A configured location is used as written. <see cref="Identity"/> and <see cref="SamePath"/> are the one
/// answer to "are these the same place", by the platform's own rule.</item>
/// <item><see cref="Replace"/> commits a file written beside its target, so a reader sees the old file or the new one.</item>
/// <item><see cref="InMemory"/> names a store that lives in memory; it has no path, and lives as long as whatever the
/// route holder keeps open for it.</item>
/// </list>
/// </remarks>
public sealed partial class LocalRoute : IEquatable<LocalRoute>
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
        var emitted = Spell(defaultPath);
        if (System.IO.Path.IsPathRooted(emitted) || !koan.Contains(System.IO.Path.GetFullPath(emitted, koan.Path)))
            throw new ArgumentException(
                $"The default local route '{defaultPath}' must be a relative path under '{DefaultRoot}'.", nameof(defaultPath));
        return new LocalRoute(System.IO.Path.GetFullPath(emitted, koan.Path), inMemory: false);
    }

    /// <summary>
    /// The spelling of a name Koan itself puts on disk: lower case. Everything Koan emits (a default location, a file
    /// or directory placed under a route) is spelled this way, so one logical name is one file on every file system,
    /// including those that tell <c>Todo.json</c> from <c>todo.json</c>. A location the operator configured is not
    /// emitted by Koan and is never respelled: it names a place that already exists as written.
    /// </summary>
    public static string Spell(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.ToLowerInvariant();
    }

    /// <summary>Whether this platform's file systems treat two spellings that differ only by letter case as one path.</summary>
    public static bool FoldsCase => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    /// <summary>Whether two full paths name the same place on this platform, ignoring a trailing separator.</summary>
    public static bool SamePath(string? left, string? right)
    {
        if (left is null || right is null) return left is null && right is null;
        return string.Equals(
            System.IO.Path.TrimEndingDirectorySeparator(left),
            System.IO.Path.TrimEndingDirectorySeparator(right),
            Comparison);
    }

    /// <summary>The comparer that agrees with <see cref="SamePath"/>, for a dictionary or set keyed by full path.</summary>
    public static StringComparer PathComparer => FoldsCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// The text that stands for this place when two routes are asked whether they are one store: the path as written
    /// where letter case tells files apart, and one folded spelling where it does not. Every adapter derives a
    /// file-backed store's identity from this, so none decides the platform's rule for itself.
    /// </summary>
    public string Identity => IsInMemory ? MemoryPrefix + Path : FoldsCase ? Path.ToUpperInvariant() : Path;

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
            path = System.IO.Path.Combine(path, Spell(segment));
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

    /// <summary>
    /// Commits <paramref name="temp"/> as <paramref name="path"/>, replacing what is there: a reader that opened the old
    /// file with read and delete sharing keeps reading it whole, and every later open sees the new one whole.
    /// </summary>
    /// <remarks>
    /// <para>On Windows the rename has POSIX semantics, so it replaces a file a reader holds open. Where the volume or
    /// the OS build refuses that rename, the commit falls back to <see cref="File.Move(string, string, bool)"/>, which
    /// Windows refuses while a reader holds the target; it is retried briefly and then fails with the native failure.
    /// That fallback is not atomic against open readers. Elsewhere the commit is a rename that replaces.</para>
    /// <para><paramref name="temp"/> and <paramref name="path"/> must be on the same volume (write the temporary file
    /// beside its target): the commit never copies, and on Windows a temporary file on another volume is refused.</para>
    /// </remarks>
    /// <param name="temp">The complete new file.</param>
    /// <param name="path">Where it is committed.</param>
    /// <param name="ct">Ends the fallback's retries.</param>
    /// <exception cref="ArgumentException">The two paths are on different Windows volumes.</exception>
    public static Task Replace(string temp, string path, CancellationToken ct = default)
        => Replace(temp, path, posix: true, ct);

    /// <summary>The commit, with the POSIX rename skipped when <paramref name="posix"/> is false, so a spec can force
    /// the fallback.</summary>
    internal static async Task Replace(string temp, string path, bool posix, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(temp);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        temp = System.IO.Path.GetFullPath(temp);
        path = System.IO.Path.GetFullPath(path);
        if (!OperatingSystem.IsWindows())
        {
            File.Move(temp, path, overwrite: true);
            return;
        }

        if (!string.Equals(System.IO.Path.GetPathRoot(temp), System.IO.Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"'{temp}' is not on the volume of '{path}'; write the temporary file beside its target.", nameof(temp));

        if (posix && PosixRename.Replace(temp, path)) return;

        var delay = TimeSpan.FromMilliseconds(5);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception held) when (attempt < ReplaceAttempts && IsHeld(held))
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxReplaceDelay.Ticks));
            }
        }
    }

    // About half a second in all before the native failure is thrown.
    private const int ReplaceAttempts = 8;
    private static readonly TimeSpan MaxReplaceDelay = TimeSpan.FromMilliseconds(200);
    private const int SharingViolation = unchecked((int)0x80070020);

    private static bool IsHeld(Exception error)
        => error is UnauthorizedAccessException || (error is IOException && error.HResult == SharingViolation);

    /// <inheritdoc />
    public bool Equals(LocalRoute? other)
        => other is not null && IsInMemory == other.IsInMemory && string.Equals(Path, other.Path, Comparison);

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as LocalRoute);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(IsInMemory, Path.GetHashCode(Comparison));

    /// <summary>The path, or <c>memory:{name}</c>; a route holder's key.</summary>
    public override string ToString() => IsInMemory ? MemoryPrefix + Path : Path;

    /// <summary>The comparison that agrees with <see cref="SamePath"/>, for a prefix or suffix test on a full path.</summary>
    public static StringComparison PathComparison
        => FoldsCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static StringComparison Comparison => PathComparison;

    /// <summary>Windows' rename with POSIX semantics (<c>FileRenameInfoEx</c>, replace if it exists).</summary>
    [SupportedOSPlatform("windows")]
    private static partial class PosixRename
    {
        private const uint Delete = 0x00010000;
        private const int FileRenameInfoEx = 22;
        private const uint ReplaceIfExists = 0x1;
        private const uint PosixSemantics = 0x2;
        private const int InvalidFunction = 1;
        private const int NotSupported = 50;
        private const int InvalidParameter = 87;

        /// <summary>Renames <paramref name="temp"/> over <paramref name="path"/>; false when the volume or OS build
        /// refuses the rename itself. Any other refusal is thrown as the native failure.</summary>
        public static bool Replace(string temp, string path)
        {
            temp = Extended(temp);
            path = Extended(path);
            using var file = CreateFile(temp, Delete, FileShare.Read | FileShare.Write | FileShare.Delete, 0, FileMode.Open, 0, 0);
            if (file.IsInvalid) throw Native(Marshal.GetLastPInvokeError());

            // FILE_RENAME_INFO: flags (a DWORD, padded to a pointer), the root directory handle, the name's length in
            // bytes, then the name.
            var nameOffset = 2 * IntPtr.Size + sizeof(uint);
            var info = new byte[nameOffset + (path.Length + 1) * sizeof(char)];
            BinaryPrimitives.WriteUInt32LittleEndian(info, ReplaceIfExists | PosixSemantics);
            BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(2 * IntPtr.Size), (uint)(path.Length * sizeof(char)));
            MemoryMarshal.AsBytes(path.AsSpan()).CopyTo(info.AsSpan(nameOffset));

            if (SetFileInformationByHandle(file, FileRenameInfoEx, info, (uint)info.Length)) return true;
            var error = Marshal.GetLastPInvokeError();
            return error is InvalidFunction or NotSupported or InvalidParameter ? false : throw Native(error);
        }

        // These calls go to the OS as given, without the long-path handling System.IO applies, so a path near or past
        // MAX_PATH takes the extended-length form here. Shorter paths are passed unchanged.
        private const int LongPath = 248;

        private static string Extended(string path)
        {
            if (path.Length < LongPath || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            var full = System.IO.Path.GetFullPath(path);
            return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
        }

        private static Exception Native(int error) => Marshal.GetExceptionForHR(unchecked((int)(0x80070000 | (uint)error)))!;

        [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
        private static partial SafeFileHandle CreateFile(string name, uint access, FileShare share, nint security, FileMode mode, uint flags, nint template);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, byte[] info, uint size);
    }

    private bool Contains(string full)
    {
        var relative = System.IO.Path.GetRelativePath(Path, full);
        return !(System.IO.Path.IsPathRooted(relative)
                 || relative.Equals("..", StringComparison.Ordinal)
                 || relative.StartsWith(".." + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal)
                 || relative.StartsWith(".." + System.IO.Path.AltDirectorySeparatorChar, StringComparison.Ordinal));
    }
}
