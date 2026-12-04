using System.Collections.Concurrent;

namespace Koan.Data.Connector.Json.Runtime;

/// <summary>Owns each Koan host's admission bound and shares live file snapshots across this process.</summary>
internal sealed class JsonFileRegistry : IDisposable
{
    internal static StringComparer PathComparer { get; } = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private static readonly Dictionary<string, JsonFileSlot> PhysicalFiles = new(PathComparer);
    private static readonly object PhysicalAdmission = new();
    private readonly ConcurrentDictionary<string, JsonFileSlot> _files = new(PathComparer);
    private readonly object _admission = new();
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, Infrastructure.Constants.Provider.IndividualFileLockStripes)
        .Select(static _ => new SemaphoreSlim(1, 1)).ToArray();
    private bool _disposed;

    internal SemaphoreSlim Gate(string address)
    {
        var canonical = CanonicalAddress(address);
        var hash = unchecked((uint)PathComparer.GetHashCode(canonical));
        return Gates[hash % (uint)Gates.Length];
    }

    /// <summary>Canonicalizes path spelling and existing directory links to the addressed directory entry.</summary>
    internal static string CanonicalAddress(string path)
    {
        var full = Path.GetFullPath(path);
        var parent = Path.GetDirectoryName(full);
        if (parent is null) return full;

        var root = Path.GetPathRoot(parent)!;
        var current = root;
        foreach (var segment in Path.GetRelativePath(root, parent)
                     .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            if ((attributes & FileAttributes.Directory) == 0) continue;
            var info = new DirectoryInfo(current);
            current = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? info.FullName;
        }
        return Path.GetFullPath(Path.Combine(current, Path.GetFileName(full)));
    }

    internal bool TryGet(string canonicalPath, out JsonFileSlot slot) =>
        _files.TryGetValue(CanonicalAddress(canonicalPath), out slot!);

    internal JsonFileSlot Get(string canonicalPath)
    {
        canonicalPath = CanonicalAddress(canonicalPath);
        if (_files.TryGetValue(canonicalPath, out var existing)) return existing;

        lock (_admission)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_files.TryGetValue(canonicalPath, out existing)) return existing;
            if (_files.Count >= Infrastructure.Constants.Provider.MaximumFilesPerHost)
            {
                throw new InvalidOperationException(
                    $"JSON reached the host bound of {Infrastructure.Constants.Provider.MaximumFilesPerHost} " +
                    "canonical entity files. Use a database adapter for a larger or dynamically partitioned store.");
            }

            lock (PhysicalAdmission)
            {
                if (!PhysicalFiles.TryGetValue(canonicalPath, out var admitted))
                {
                    admitted = new JsonFileSlot(canonicalPath, Gate(canonicalPath));
                    PhysicalFiles.Add(canonicalPath, admitted);
                }
                admitted.AddOwner();
                _files[canonicalPath] = admitted;
                return admitted;
            }
        }
    }

    internal void Release(JsonFileSlot slot)
    {
        lock (PhysicalAdmission)
        {
            if (!slot.ReleaseOwner()) return;
            if (PhysicalFiles.TryGetValue(slot.Path, out var current) && ReferenceEquals(current, slot))
                PhysicalFiles.Remove(slot.Path);
        }
    }

    public void Dispose()
    {
        lock (_admission)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var slot in _files.Values) Release(slot);
            _files.Clear();
        }
    }
}

internal sealed class JsonFileSlot(string path, SemaphoreSlim gate)
{
    private JsonFileSnapshot? _snapshot;
    private int _owners;

    internal string Path { get; } = path;
    internal SemaphoreSlim Gate { get; } = gate;
    internal JsonFileSnapshot? Snapshot => Volatile.Read(ref _snapshot);
    internal void Publish(JsonFileSnapshot snapshot) => Volatile.Write(ref _snapshot, snapshot);
    internal void AddOwner() => _owners++;
    internal bool ReleaseOwner() => --_owners == 0;
}

internal sealed record JsonFileSnapshot(Type RootType, Type KeyType, object Records);
