using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Storage.Abstractions;
using Koan.Storage.Connector.Local.Infrastructure;
using Koan.Storage.Streams;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Koan.Storage.Connector.Local;

/// <summary>
/// A content-addressed store of files under the application's own local route (owner decision, 2026-12-03). Within a
/// container each distinct content is one blob, <c>blobs/&lt;h0h1&gt;/&lt;h2h3&gt;/&lt;sha256&gt;[.ext]</c> with its record
/// <c>&lt;sha256&gt;.koan.json</c> beside it, and each key is one instance, <c>names/&lt;key&gt;.koan.json</c>, naming
/// its blob. <c>names/</c> is the truth; a blob's instance count is a cache of it, corrected by the sweep. Every file is
/// written under <c>tmp/</c> and committed by core's <see cref="LocalRoute.Replace(string, string, CancellationToken)"/>.
/// Reaching nothing over a network, it has no probe: its node's steps prove the base directory writable and sweep.
/// </summary>
/// <remarks>One process per base directory: the locks that keep counts and instances in step are in-process.</remarks>
[ProviderPriority(0)]
public sealed partial class LocalStorageProvider : IBlobStore, IRangedRead, IServerSideCopy, IListOperations, ITypedListing, IContentHashes
{
    /// <summary>The ending of the store's own records; a key segment may not end in it.</summary>
    internal const string RecordSuffix = ".koan.json";

    private const string BlobsDirectory = "blobs";
    private const string NamesDirectory = "names";
    private const string TempDirectory = "tmp";

    // A file being written carries this mark and 32 hex digits until its rename commits it.
    private const string TempMark = ".koan-tmp-";

    private const int BufferSize = 64 * 1024;

    // The characters a file name refuses on some host, so a key written on one host reads on every other; keys and
    // containers are lower case, so a case-insensitive volume never folds two names into one file; a key segment never
    // ends as a record does, so no instance's path is another's directory.
    private static readonly StorageNames FileNames = new()
    {
        Keys = StorageNames.Default.Keys with
        {
            Casing = StorageNameCasing.Lower,
            Forbidden = "<>:\"|?*\\",
            ForbiddenEndings = [RecordSuffix]
        },
        Containers = StorageNames.Default.Containers with { Casing = StorageNameCasing.Lower, Forbidden = "<>:\"|?*\\/" }
    };

    private static readonly FailureMap NativeFailures = new FailureMap()
        .For<FileNotFoundException>(AdapterFailureKind.NotFound)
        .For<DirectoryNotFoundException>(AdapterFailureKind.NotFound);

    private readonly LocalRoute _route;
    private readonly LocalStorageOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Stripes _keys = new();
    private readonly Stripes _blobs = new();

    public LocalStorageProvider(IOptions<LocalStorageOptions> options, TimeProvider? time = null, ILogger<LocalStorageProvider>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _route = LocalRoute.Of(_options.BasePath, "storage");
        _time = time ?? TimeProvider.System;
        _logger = logger ?? NullLogger<LocalStorageProvider>.Instance;
    }

    public string Name => LocalStorageConstants.ProviderName;
    public StorageProviderPlacement Placement => StorageProviderPlacement.Local;
    public StorageNames Names => FileNames;
    public FailureMap Failures => NativeFailures;

    /// <summary>The store's node: its route is the base directory; its steps prove that directory writable, then sweep.</summary>
    public NodeDeclaration Node => new($"storage:{Name}", "storage")
    {
        Owner = this,
        Route = _route.Path,
        Steps = [new Writable(_route), new Swept(this)]
    };

    // ---- write ----

    public async Task<WrittenObject> Write(ContainerName container, ObjectKey key, HashedContent content, string? contentType, CancellationToken ct = default)
    {
        var temp = await Spill(container.Value, content, ct);
        try
        {
            using (await _keys.Hold(container.Value, key.Value, ct))
            {
                var blob = await Acquire(container.Value, temp, content.Sha256, content.Length, Extension(key.Value), contentType, ct);
                var instance = await Commit(container.Value, key, blob, contentType, ct);
                return new WrittenObject(ETag(instance.Sha256), instance.Changed);
            }
        }
        finally
        {
            Discard(temp);
        }
    }

    // The bytes, once per container: an existing blob gains an instance and the temporary copy is discarded; a new one
    // is renamed into place first. A copy within the container passes no temporary file and needs the blob to exist.
    private async Task<LocalBlob> Acquire(string container, string? temp, string sha, long length, string? extension, string? contentType, CancellationToken ct)
    {
        using (await _blobs.Hold(container, sha, ct))
        {
            var record = await Read(BlobRecord(container, sha), LocalJson.Default.LocalBlob, ct);
            if (record is null && temp is null)
                throw new FileNotFoundException($"The blob '{sha}' in '{container}' is gone; the sweep removes what still names it.");

            record = record is null
                ? new LocalBlob(sha, length, extension, contentType, 1)
                : record with { Instances = record.Instances + 1 };

            var path = BlobPath(container, sha, record.Extension);
            if (temp is not null && !File.Exists(path)) await Place(temp, path, ct);

            await Record(container, BlobRecord(container, sha), record, LocalJson.Default.LocalBlob, ct);
            return record;
        }
    }

    // The key's instance names the blob; the blob it named before, if any, gives up an instance. Under the key's lock.
    private async Task<LocalInstance> Commit(string container, ObjectKey key, LocalBlob blob, string? contentType, CancellationToken ct)
    {
        var path = InstancePath(container, key.Value);
        var previous = await Read(path, LocalJson.Default.LocalInstance, ct);
        var instance = new LocalInstance(key.Value, key.Given, blob.Sha256, blob.Length, blob.Extension, contentType, _time.GetUtcNow());
        await Record(container, path, instance, LocalJson.Default.LocalInstance, ct);
        if (previous is not null) await Release(container, previous.Sha256, ct);
        return instance;
    }

    // One instance fewer; the last one takes the blob and its record with it.
    private async Task Release(string container, string sha, CancellationToken ct)
    {
        using (await _blobs.Hold(container, sha, ct))
        {
            var record = await Read(BlobRecord(container, sha), LocalJson.Default.LocalBlob, ct);
            if (record is null) return;
            if (record.Instances > 1)
            {
                await Record(container, BlobRecord(container, sha), record with { Instances = record.Instances - 1 }, LocalJson.Default.LocalBlob, ct);
                return;
            }

            Remove(BlobPath(container, sha, record.Extension));
            Remove(BlobRecord(container, sha));
        }
    }

    // ---- read ----

    public async Task<Stream> OpenRead(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        var path = InstancePath(container.Value, key.Value);
        var instance = await Read(path, LocalJson.Default.LocalInstance, ct) ?? throw Missing(container, key);
        while (true)
        {
            try
            {
                return Open(BlobPath(container.Value, instance.Sha256, instance.Extension));
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                // An overwrite released the blob between the record and the open: read the key again, once per change.
                var current = await Read(path, LocalJson.Default.LocalInstance, ct) ?? throw Missing(container, key);
                if (current.Sha256 == instance.Sha256) throw;
                instance = current;
            }
        }
    }

    public async Task<(Stream Stream, long? Length)> OpenReadRange(ContainerName container, ObjectKey key, long from, long? to, CancellationToken ct = default)
    {
        var file = await OpenRead(container, key, ct);
        var length = file.Length;
        if (from >= length)
        {
            await file.DisposeAsync();
            return (Stream.Null, 0);
        }

        var count = (to.HasValue ? Math.Min(to.Value, length - 1) : length - 1) - from + 1;
        return (await BlobStreams.Slice(file, from, count, ct), count);
    }

    /// <summary>From the key's instance alone: the blob is never opened.</summary>
    public async Task<ObjectStat?> Head(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        var instance = await Read(InstancePath(container.Value, key.Value), LocalJson.Default.LocalInstance, ct);
        return instance is null ? null : new ObjectStat(instance.Length, instance.ContentType, instance.Changed, ETag(instance.Sha256));
    }

    /// <summary>The SHA-256 its record holds: content-addressed, the instance names its blob by it.</summary>
    public async ValueTask<string?> ContentHash(ContainerName container, ObjectKey key, CancellationToken ct = default)
        => (await Read(InstancePath(container.Value, key.Value), LocalJson.Default.LocalInstance, ct))?.Sha256;

    // ---- delete and copy ----

    public async Task<bool> Delete(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        using (await _keys.Hold(container.Value, key.Value, ct))
        {
            var path = InstancePath(container.Value, key.Value);
            var instance = await Read(path, LocalJson.Default.LocalInstance, ct);
            if (instance is null) return false;
            Remove(path);
            await Release(container.Value, instance.Sha256, ct);
            return true;
        }
    }

    /// <summary>Within a container, a new instance of the same blob; across containers, the bytes are copied (L6).</summary>
    public async Task<bool> Copy(ContainerName sourceContainer, ObjectKey sourceKey, ContainerName targetContainer, ObjectKey targetKey, CancellationToken ct = default)
    {
        var sameContainer = sourceContainer.Value == targetContainer.Value;
        if (sameContainer && sourceKey.Value == targetKey.Value) return true;

        var source = await Read(InstancePath(sourceContainer.Value, sourceKey.Value), LocalJson.Default.LocalInstance, ct)
                     ?? throw Missing(sourceContainer, sourceKey);
        if (sameContainer)
        {
            using (await _keys.Hold(targetContainer.Value, targetKey.Value, ct))
            {
                var blob = await Acquire(targetContainer.Value, null, source.Sha256, source.Length, source.Extension, source.ContentType, ct);
                await Commit(targetContainer.Value, targetKey, blob, source.ContentType, ct);
            }

            return true;
        }

        await using var bytes = await OpenRead(sourceContainer, sourceKey, ct);
        await using var content = new HashedContent(bytes);
        await Write(targetContainer, targetKey, content, source.ContentType, ct);
        return true;
    }

    // ---- listing: a walk of names/ ----

    public async IAsyncEnumerable<ListedBlob> ListObjects(ContainerName container, string? prefix = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var instance in Instances(container.Value, prefix, ct))
            yield return new ListedBlob(instance.Key, instance.Length, instance.Changed, ETag(instance.Sha256));
    }

    /// <summary>The listing with each object's content type, from its instance.</summary>
    public async IAsyncEnumerable<StorageObjectInfo> ListTyped(ContainerName container, string? prefix = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var instance in Instances(container.Value, prefix, ct))
            yield return new StorageObjectInfo(instance.Key, instance.Length, instance.Changed, instance.ContentType, ETag(instance.Sha256));
    }

    private async IAsyncEnumerable<LocalInstance> Instances(string container, string? prefix, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var path in InstanceFiles(_route.Combine(container, NamesDirectory), prefix))
        {
            ct.ThrowIfCancellationRequested();
            if (await Read(path, LocalJson.Default.LocalInstance, ct) is { } instance) yield return instance; // one removed since the walk saw it is absent
        }
    }

    // Each instance file whose key starts with the prefix, walking only the directory the prefix's whole segments name.
    private static IEnumerable<string> InstanceFiles(string names, string? prefix)
    {
        var start = names;
        var slash = string.IsNullOrEmpty(prefix) ? -1 : prefix.LastIndexOf('/');
        if (slash > 0 && prefix![..slash].Split('/').All(static segment => segment is not ("" or "." or "..")))
            start = Path.Combine(names, prefix[..slash]);
        if (!Directory.Exists(start)) yield break;

        foreach (var path in Directory.EnumerateFiles(start, "*" + RecordSuffix, SearchOption.AllDirectories))
        {
            if (string.IsNullOrEmpty(prefix) || KeyOf(names, path).StartsWith(prefix, StringComparison.Ordinal)) yield return path;
        }
    }

    // ---- the layout ----

    private string InstancePath(string container, string key) => _route.Combine(container, NamesDirectory, key + RecordSuffix);

    private static string KeyOf(string names, string path)
        => Path.GetRelativePath(names, path)[..^RecordSuffix.Length].Replace(Path.DirectorySeparatorChar, '/');

    private string BlobPath(string container, string sha, string? extension)
        => _route.Combine(container, BlobsDirectory, sha[..2], sha[2..4], extension is null ? sha : $"{sha}.{extension}");

    private string BlobRecord(string container, string sha) => _route.Combine(container, BlobsDirectory, sha[..2], sha[2..4], sha + RecordSuffix);

    private string TempPath(string container) => _route.Combine(container, TempDirectory, TempMark + Guid.CreateVersion7().ToString("N"));

    // L8: after the last '.' of the key's last segment, 1 to 16 of [a-z0-9]; otherwise none.
    private static string? Extension(string key)
    {
        var segment = key[(key.LastIndexOf('/') + 1)..];
        var dot = segment.LastIndexOf('.');
        if (dot < 0) return null;
        var extension = segment[(dot + 1)..];
        return extension.Length is >= 1 and <= 16 && extension.All(static c => c is >= 'a' and <= 'z' or >= '0' and <= '9') ? extension : null;
    }

    private static string ETag(string sha) => $"\"{sha}\"";

    // ---- files ----

    private async Task<string> Spill(string container, Stream content, CancellationToken ct)
    {
        var temp = TempPath(container);
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        try
        {
            await using var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await content.CopyToAsync(target, ct);
            await target.FlushAsync(ct);
            return temp;
        }
        catch
        {
            Discard(temp);
            throw;
        }
    }

    // A record is written under tmp/ and committed over its target: a reader sees the old record or the new.
    private async Task Record<T>(string container, string path, T value, JsonTypeInfo<T> type, CancellationToken ct)
    {
        var temp = TempPath(container);
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        try
        {
            await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(value, type), ct);
            await Place(temp, path, ct);
        }
        finally
        {
            Discard(temp);
        }
    }

    // Commits temp as path in a directory made for it. The sweep prunes a settled empty directory, so one it removes
    // between the two is made again, once: a second loss in the same instant is a failure, not a loop.
    private static async Task Place(string temp, string path, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        try
        {
            await LocalRoute.Replace(temp, path, ct);
        }
        catch (DirectoryNotFoundException)
        {
            Directory.CreateDirectory(directory);
            await LocalRoute.Replace(temp, path, ct);
        }
    }

    private static async Task<T?> Read<T>(string path, JsonTypeInfo<T> type, CancellationToken ct) where T : class
    {
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
            return await JsonSerializer.DeserializeAsync(file, type, ct);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    // Shared for delete, so a reader holding a blob open never stops a writer from releasing it.
    private static FileStream Open(string path)
        => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, BufferSize, FileOptions.Asynchronous | FileOptions.RandomAccess);

    private static void Remove(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    // A temporary file left behind by a failure is the sweep's; the failure that left it is the one that counts.
    private static void Discard(string path)
    {
        try { Remove(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static FileNotFoundException Missing(ContainerName container, ObjectKey key)
        => new($"No object '{key.Value}' in '{container.Logical}'.");

    // In-process locks striped by (container, name): keys for an instance's read-commit-release, blobs for a count.
    // A key's lock may be held while a blob's is taken, never the reverse, and never two of one kind at once.
    private sealed class Stripes
    {
        private readonly SemaphoreSlim[] _locks = Enumerable.Range(0, 64).Select(static _ => new SemaphoreSlim(1, 1)).ToArray();

        public async ValueTask<Held> Hold(string container, string name, CancellationToken ct)
        {
            var gate = _locks[(uint)HashCode.Combine(container, name) % (uint)_locks.Length];
            await gate.WaitAsync(ct);
            return new Held(gate);
        }
    }

    private readonly struct Held(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    /// <summary>Validate: the base directory exists or can be made, and a file can be written in it.</summary>
    private sealed class Writable(LocalRoute route) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Validate;
        public int Order => 0;
        public string Id => "storage:local:base-writable";

        public async ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
        {
            var probe = route.Combine("writable" + TempMark + Guid.CreateVersion7().ToString("N"));
            try
            {
                route.EnsureDirectory();
                await File.WriteAllBytesAsync(probe, [], ct);
                File.Delete(probe);
                return StepVerdict.Fine;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return StepVerdict.CouldNot(AdapterReason.Misconfigured,
                    $"Local storage cannot write under '{route.Path}': {error.Message}",
                    $"Grant the process write access there, or set {LocalStorageConstants.Configuration.Section}:" +
                    $"{LocalStorageConstants.Configuration.Keys.BasePath} to a directory it can write.");
            }
        }
    }
}
