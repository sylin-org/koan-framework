namespace Koan.Testing.Shared;

/// <summary>
/// The scratch folder one spec (or one fixture) owns: created when the owner is, removed when the owner is disposed.
/// A file a spec needs (a database, a marker, a content root) is named inside it, so nothing outlives its owner.
/// </summary>
internal sealed class KoanTestFolder : IDisposable
{
    public KoanTestFolder(string? prefix = null)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{prefix ?? "koan"}-{Guid.CreateVersion7():n}");
        Directory.CreateDirectory(Path);
    }

    /// <summary>The folder's full path.</summary>
    public string Path { get; }

    /// <summary>The full path of a name inside the folder.</summary>
    public string File(string name) => System.IO.Path.Combine(Path, name);

    /// <summary>
    /// Removes a database file and the files its engine keeps beside it (SQLite's write-ahead log, shared memory and journal;
    /// DuckDB's write-ahead log), so a spec that deletes its database leaves nothing of it.
    /// </summary>
    public static void DeleteDatabase(string path)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal", ".wal" })
            if (System.IO.File.Exists(path + suffix)) System.IO.File.Delete(path + suffix);
    }

    public void Dispose() => Remove(Path);

    /// <summary>Removes a folder and everything in it, retrying briefly while a store still holds a file.</summary>
    public static void Remove(string folder)
    {
        // A store may hold its file a moment after its host is disposed (a pooled connection, a memory-mapped database).
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100 * (attempt + 1));
            }
        }
    }
}
