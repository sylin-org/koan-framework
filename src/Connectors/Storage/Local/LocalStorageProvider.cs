using Koan.Storage.Abstractions;

namespace Koan.Storage.Connector.Local;

using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Routes;
using Koan.Storage.Connector.Local.Infrastructure;
using Microsoft.Extensions.Options;
using Koan.Storage;
using Koan.Storage.Streams;
using System.Security.Cryptography;
using System.Text;

[ProviderPriority(0)]
public sealed class LocalStorageProvider : IBlobStore, IRangedRead, IServerSideCopy, IListOperations
{
    // The characters a file name refuses on some host, so a key written on one host reads on every other.
    private static readonly StorageNames FileNames = new()
    {
        Keys = new() { MaxBytes = 1024, Forbidden = "<>:\"|?*\\" },
        Containers = new() { MaxBytes = 255, Forbidden = "<>:\"|?*\\/" }
    };

    private static readonly FailureMap NativeFailures = new FailureMap()
        .For<FileNotFoundException>(AdapterFailureKind.NotFound)
        .For<DirectoryNotFoundException>(AdapterFailureKind.NotFound);

    private readonly LocalRoute _route;

    public LocalStorageProvider(IOptions<LocalStorageOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _route = LocalRoute.Of(options.Value.BasePath, "storage");
        _route.EnsureDirectory();
    }

    public string Name => LocalStorageConstants.ProviderName;
    public StorageProviderPlacement Placement => StorageProviderPlacement.Local;
    public StorageNames Names => FileNames;
    public FailureMap Failures => NativeFailures;

    public async Task Write(ContainerName container, ObjectKey key, Stream content, string? contentType, CancellationToken ct = default)
    {
        var path = GetPath(container, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp-" + Guid.CreateVersion7().ToString("N");
        try
        {
            await using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await content.CopyToAsync(fs, ct);
                await fs.FlushAsync(ct);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (IOException) { /* Preserve the primary write failure. */ }
            catch (UnauthorizedAccessException) { /* Preserve the primary write failure. */ }
        }
    }

    public Task<Stream> OpenRead(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        var path = GetPath(container, key);
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.RandomAccess);
        return Task.FromResult<Stream>(fs);
    }

    public async Task<(Stream Stream, long? Length)> OpenReadRange(ContainerName container, ObjectKey key, long from, long? to, CancellationToken ct = default)
    {
        var path = GetPath(container, key);
        var fi = new FileInfo(path);
        long length = fi.Length;
        if (from >= length) return (Stream.Null, 0);
        long end = to.HasValue ? Math.Min(to.Value, length - 1) : length - 1;
        var count = end - from + 1;

        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.RandomAccess);
        return (await BlobStreams.Slice(fs, from, count, ct), count);
    }

    public Task<bool> Delete(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        var path = GetPath(container, key);
        if (!File.Exists(path)) return Task.FromResult(false);
        File.Delete(path);
        return Task.FromResult(true);
    }

    public Task<ObjectStat?> Head(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        var path = GetPath(container, key);
        if (!File.Exists(path)) return Task.FromResult<ObjectStat?>(null);
        var fi = new FileInfo(path);
        // Generate a lightweight, stable ETag from file LastWriteTimeUtc and Length (hex-encoded)
        // This avoids hashing content while still changing whenever the file is modified.
        var etag = $"\"{fi.LastWriteTimeUtc.Ticks:X}-{fi.Length:X}\"";
        var stat = new ObjectStat(fi.Length, null, fi.LastWriteTimeUtc, etag);
        return Task.FromResult<ObjectStat?>(stat);
    }

    public Task<bool> Copy(ContainerName sourceContainer, ObjectKey sourceKey, ContainerName targetContainer, ObjectKey targetKey, CancellationToken ct = default)
    {
        var src = GetPath(sourceContainer, sourceKey);
        var dst = GetPath(targetContainer, targetKey);
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase)) return Task.FromResult(true);
        File.Copy(src, dst, overwrite: true);
        return Task.FromResult(true);
    }

    private string GetPath(ContainerName container, ObjectKey key)
        => _route.Combine(container.Value, Shard(key.Value), key.Value);

    private static string Shard(string key)
    {
        using var sha1 = SHA1.Create();
        var bytes = sha1.ComputeHash(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(bytes.AsSpan(0, 2)).ToLowerInvariant();
    }

    public async IAsyncEnumerable<StorageObjectInfo> ListObjects(ContainerName container, string? prefix = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var containerPath = GetContainerPath(container);

        if (!Directory.Exists(containerPath))
            yield break;

        // Physical files live under an opaque shard directory. Enumerate below each shard, reconstruct the
        // provider key relative to that shard, then apply the logical prefix. Prefixes therefore work for both
        // flat and nested keys without exposing or depending on the sharding scheme.
        foreach (var shardPath in Directory.EnumerateDirectories(containerPath))
        {
            foreach (var filePath in Directory.EnumerateFiles(shardPath, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();

                StorageObjectInfo? objectInfo = null;
                try
                {
                    var fileInfo = new FileInfo(filePath);
                    if (!fileInfo.Exists || fileInfo.Name.Contains(".tmp-", StringComparison.Ordinal)) continue;

                    var relativePath = Path.GetRelativePath(shardPath, filePath);
                    var storageKey = relativePath.Replace(Path.DirectorySeparatorChar, '/');
                    if (!string.IsNullOrEmpty(prefix) &&
                        !storageKey.StartsWith(prefix, StringComparison.Ordinal))
                        continue;

                    objectInfo = new StorageObjectInfo(
                        Key: storageKey,
                        Size: fileInfo.Length,
                        LastModified: fileInfo.LastWriteTimeUtc,
                        ContentType: null,
                        ETag: $"\"{fileInfo.LastWriteTimeUtc.Ticks:X}-{fileInfo.Length:X}\"");
                }
                catch (IOException)
                {
                    // A concurrently removed or moved object is simply absent from this listing snapshot.
                    continue;
                }

                if (objectInfo is not null) yield return objectInfo;
                await Task.Yield();
            }
        }
    }

    private string GetContainerPath(ContainerName container) => _route.Combine(container.Value);
}

