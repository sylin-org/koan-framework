namespace Koan.Core.Security;

/// <summary>
/// The one owner of temporary storage for sensitive bytes (entity rows, analytics exports, attachments,
/// extracted native code). The system temp directory is shared, so a plain <c>Path.GetTempPath()</c> file
/// or directory takes the process umask and is typically readable by every local user. Everything made
/// here is owner-only (directories 0700, files 0600) on Unix; on Windows the temp directory is already
/// per-user, so the modes are a no-op.
/// </summary>
public static class PrivateTemp
{
    private const string RootName = "koan-private";

    /// <summary>Owner read, write and traverse: the mode of every directory made here.</summary>
    public const UnixFileMode OwnerDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>Owner read and write: the mode of every file made here.</summary>
    public const UnixFileMode OwnerFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private const UnixFileMode GroupAndOther =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <summary>
    /// A stable, reusable owner-only directory under <c>&lt;temp&gt;/koan-private-&lt;user&gt;/&lt;segments&gt;</c>, a root per account so users sharing one temp directory never meet. An existing
    /// directory that grants group or other access is refused rather than trusted: another user may have
    /// planted it before this process asked.
    /// </summary>
    public static string Shared(params string[] segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), UserRoot());
        Ensure(path);
        foreach (var segment in segments)
        {
            path = System.IO.Path.Combine(path, segment);
            Ensure(path);
        }
        return path;
    }

    /// <summary>A new owner-only directory unique to this call, named <c>&lt;prefix&gt;-&lt;guid&gt;</c>. The caller deletes it.</summary>
    public static string Unique(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        var path = System.IO.Path.Combine(Shared(), $"{prefix}-{Guid.CreateVersion7():N}");
        CreateOwnerDirectory(path);
        return path;
    }

    /// <summary>Creates a new file that must not already exist, readable and writable by the owner only.</summary>
    public static FileStream Create(string path, FileOptions options = FileOptions.None, FileAccess access = FileAccess.ReadWrite, FileShare share = FileShare.None)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var create = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = access,
            Share = share,
            BufferSize = 16 * 1024,
            Options = options
        };
        // Windows has no Unix modes: a per-user temp directory is already private to the account there.
        if (!OperatingSystem.IsWindows()) create.UnixCreateMode = OwnerFile;
        return new FileStream(path, create);
    }

    private static void CreateOwnerDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) System.IO.Directory.CreateDirectory(path);
        else System.IO.Directory.CreateDirectory(path, OwnerDirectory);
    }

    // The system temp directory is shared by every user on a Unix host, so the root carries the account name:
    // two users (a CI user then the app user, or a container that switches user) each get their own 0700 root
    // instead of the second one failing to write into the first one's directory.
    private static string UserRoot()
    {
        var user = Environment.UserName;
        if (string.IsNullOrWhiteSpace(user)) return RootName;
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var safe = new string(user.Select(c => Array.IndexOf(invalid, c) >= 0 || c == ' ' ? '_' : c).ToArray());
        return $"{RootName}-{safe}";
    }

    private static void Ensure(string path)
    {
        CreateOwnerDirectory(path);
        if (OperatingSystem.IsWindows()) return;
        if ((File.GetUnixFileMode(path) & GroupAndOther) != 0)
            throw new UnauthorizedAccessException(
                $"The temporary directory '{path}' exists but grants access beyond its owner. Remove it, or set it to mode 0700, so Koan can keep sensitive temporary data private.");
    }
}
