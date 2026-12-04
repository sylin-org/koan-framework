using Koan.Core.Capabilities;
using Koan.Core.Failures;
using Koan.Storage.Abstractions;
using Koan.Storage.Routing;
using Koan.Storage.Streams;

namespace Koan.Storage;

using Microsoft.Extensions.Logging;

internal sealed class StorageService : IStorageService
{
    private readonly ILogger<StorageService> _logger;
    private readonly StorageRoutingPlan _routing;
    private readonly Catalogue.StorageCatalogue? _catalogue;
    private readonly TimeProvider _time;

    public StorageService(
        ILogger<StorageService> logger,
        StorageRoutingPlan routing,
        Catalogue.StorageCatalogue? catalogue = null,
        TimeProvider? time = null)
    {
        _logger = logger;
        _routing = routing;
        _catalogue = catalogue;
        _time = time ?? TimeProvider.System;
    }

    public async Task<StorageObject> Put(string profile, string container, string key, Stream content, string? contentType, CancellationToken ct = default)
    {
        var at = Resolve(profile, container, key);
        await Call(at, () => Provisioned(at, ct).AsTask(), repeatable: true);

        // One pass: the store reads the content to its end, and that read is the hash and the length (ruling L1).
        await using var hashed = new HashedContent(content);
        var written = await Call(at, () => at.Store.Write(at.Container, at.Key, hashed, contentType, ct), repeatable: false);
        if (!hashed.Ended)
            throw new InvalidOperationException($"Storage provider '{at.Store.Name}' returned from Write before reading the content to its end.");

        await Catalogued(at, contentType, hashed.Length, hashed.Sha256, written, ct);
        return Stored(at, contentType, hashed.Length, hashed.Sha256, written.ETag);
    }

    public Task<Stream> Read(string profile, string container, string key, CancellationToken ct = default)
    {
        var at = Resolve(profile, container, key);
        return Call(at, () => at.Store.OpenRead(at.Container, at.Key, ct), repeatable: true);
    }

    // Range meaning (storage layer 3): inclusive; the end clamps to the last byte; a range that starts past the end is
    // not satisfiable; any range of an empty object is empty. The store returns bytes and length; the meaning is here.
    public async Task<(Stream Stream, long? Length)> ReadRange(string profile, string container, string key, long? from, long? to, CancellationToken ct = default)
    {
        var start = from ?? 0;
        ArgumentOutOfRangeException.ThrowIfNegative(start, nameof(from));
        if (to is { } end && end < start)
            throw new ArgumentOutOfRangeException(nameof(to), to, $"A range ends at or after it starts ({start}).");

        var at = Resolve(profile, container, key);
        if (at.Binding.Get<IRangedRead>() is not { } ranged) return await Sliced(at, start, to, ct);

        AdapterFailureException? unsatisfiable = null;
        try
        {
            var read = await Call(at, () => ranged.OpenReadRange(at.Container, at.Key, start, to, ct), repeatable: true);
            if (read.Length != 0) return read;
            await read.Stream.DisposeAsync();
        }
        catch (AdapterFailureException failure) when (failure.Meaning.FamilyKind is StorageFailureKind.RangeNotSatisfiable)
        {
            unsatisfiable = failure;
        }

        // No byte came back: an empty object answers every range with nothing; any other object did not hold it.
        if (await Head(at, ct) is { Length: 0 }) return (Stream.Null, 0);
        throw unsatisfiable ?? Failure(
            at,
            StorageFailures.RangeNotSatisfiable,
            nativeCode: null,
            repeatable: false,
            $"The range starting at byte {start} is past the end of '{at.Key}' in container '{at.Container.Logical}'.");
    }

    // A store that cannot read a range natively: its length from Head, the same meaning, then a slice of the whole read.
    private async Task<(Stream Stream, long? Length)> Sliced(Target at, long start, long? to, CancellationToken ct)
    {
        var stat = await Head(at, ct) ?? throw Failure(
            at,
            AdapterFailureKind.NotFound,
            nativeCode: null,
            repeatable: false,
            $"'{at.Key}' in container '{at.Container.Logical}' does not exist on store '{at.Store.Name}'.");

        long? count = to is { } end ? end - start + 1 : null;
        if (stat.Length is { } length)
        {
            if (length == 0) return (Stream.Null, 0);
            if (start >= length)
            {
                throw Failure(
                    at,
                    StorageFailures.RangeNotSatisfiable,
                    nativeCode: null,
                    repeatable: false,
                    $"The range starting at byte {start} is past the end of '{at.Key}' in container '{at.Container.Logical}'.");
            }

            count = Math.Min(to ?? length - 1, length - 1) - start + 1;
        }

        var whole = await Call(at, () => at.Store.OpenRead(at.Container, at.Key, ct), repeatable: true);
        return (await BlobStreams.Slice(whole, start, count, ct), count);
    }

    public async Task<bool> Delete(string profile, string container, string key, CancellationToken ct = default)
    {
        var at = Resolve(profile, container, key);
        var removed = await OrAbsent(at, () => at.Store.Delete(at.Container, at.Key, ct), absent: false);
        await Uncatalogued(at, ct);
        return removed;
    }

    public async Task<bool> Exists(string profile, string container, string key, CancellationToken ct = default)
        => await Head(profile, container, key, ct).ConfigureAwait(false) is not null;

    public Task<ObjectStat?> Head(string profile, string container, string key, CancellationToken ct = default)
        => Head(Resolve(profile, container, key), ct);

    public async Task<StorageObject> TransferToProfile(string sourceProfile, string sourceContainer, string key, string targetProfile, string? targetContainer = null, bool deleteSource = false, CancellationToken ct = default)
    {
        var src = Resolve(sourceProfile, sourceContainer, key);
        var dst = Resolve(targetProfile, targetContainer, key);

        // Attempt server-side copy when possible
        if (ReferenceEquals(src.Store, dst.Store) && src.Binding.Get<IServerSideCopy>() is { } ssc)
        {
            await Call(dst, () => Provisioned(dst, ct).AsTask(), repeatable: true);
            var ok = await Call(src, () => ssc.Copy(src.Container, src.Key, dst.Container, dst.Key, ct), repeatable: true);
            if (ok)
            {
                if (deleteSource && src.Container != dst.Container)
                {
                    await Call(src, () => src.Store.Delete(src.Container, src.Key, ct), repeatable: true);
                    await Uncatalogued(src, ct);
                }

                var stat = await Head(dst, ct);
                await Catalogued(dst, stat?.ContentType, stat?.Length ?? 0, hash: null, new WrittenObject(stat?.ETag, stat?.LastModified), ct);
                return Stored(dst, stat?.ContentType, stat?.Length ?? 0, hashHex: null, stat?.ETag);
            }
        }

        // Stream copy fallback, keeping the source's content type
        await using var read = await Call(src, () => src.Store.OpenRead(src.Container, src.Key, ct), repeatable: true);
        var type = (await Head(src, ct).ConfigureAwait(false))?.ContentType;
        var obj = await Put(targetProfile, dst.Container.Logical, key, read, type, ct);
        if (deleteSource)
        {
            await Call(src, () => src.Store.Delete(src.Container, src.Key, ct), repeatable: true);
            await Uncatalogued(src, ct);
        }

        return obj;
    }

    public Task<Uri> PresignRead(string profile, string container, string key, TimeSpan expiry, CancellationToken ct = default)
    {
        var at = Resolve(profile, container, key);
        var presign = at.Binding.Get<IPresignOperations>() ?? throw Absent<IPresignOperations>(profile, at.Store, "a presigned URL");
        var bounded = Bounded(presign, expiry);
        return Call(at, () => presign.PresignRead(at.Container, at.Key, bounded, ct), repeatable: true);
    }

    public async Task<Uri?> TryPresignRead(string profile, string container, string key, TimeSpan expiry, CancellationToken ct = default)
    {
        var at = Resolve(profile, container, key);
        if (at.Binding.Get<IPresignOperations>() is not { } presign) return null;
        var bounded = Bounded(presign, expiry);
        return await Call(at, () => presign.PresignRead(at.Container, at.Key, bounded, ct), repeatable: true).ConfigureAwait(false);
    }

    public Task<Uri> PresignWrite(string profile, string container, string key, TimeSpan expiry, string? contentType = null, CancellationToken ct = default)
    {
        var at = Resolve(profile, container, key);
        var presign = at.Binding.Get<IPresignOperations>() ?? throw Absent<IPresignOperations>(profile, at.Store, "a presigned URL");
        var bounded = Bounded(presign, expiry);
        return Call(at, () => presign.PresignWrite(at.Container, at.Key, bounded, contentType, ct), repeatable: true);
    }

    public IAsyncEnumerable<StorageObjectInfo> ListObjects(string profile, string container, string? prefix = null, StorageListing listing = StorageListing.Complete, CancellationToken ct = default)
    {
        var at = Resolve(profile, container, key: null);
        var list = at.Binding.Get<IListOperations>() ?? throw Absent<IListOperations>(profile, at.Store, "a listing");
        prefix = at.Store.Names.Prefix(prefix);
        return _catalogue is not null && at.Node is { } node
            ? Listed(at, node.Id, list, prefix, listing, ct)
            : FromStore(at, list, prefix, listing, ct);
    }

    // A container the catalogue holds current is listed from it, with content type and hash; otherwise the store answers.
    private async IAsyncEnumerable<StorageObjectInfo> Listed(
        Target at,
        string node,
        IListOperations list,
        string? prefix,
        StorageListing listing,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var rows = await _catalogue!.Listing(at.Store, node, at.Container, prefix, ct).ConfigureAwait(false);
        await foreach (var item in (rows ?? FromStore(at, list, prefix, listing, ct)).WithCancellation(ct).ConfigureAwait(false))
            yield return listing == StorageListing.Fast ? item with { ContentType = null } : item;
    }

    private IAsyncEnumerable<StorageObjectInfo> FromStore(Target at, IListOperations list, string? prefix, StorageListing listing, CancellationToken ct)
    {
        if (listing == StorageListing.Complete && at.Binding.Get<ITypedListing>() is { } typed)
            return List(at, typed.ListTyped(at.Container, prefix, ct), ct);

        var listed = List(at, Untyped(list.ListObjects(at.Container, prefix, ct)), ct);
        return listing == StorageListing.Complete ? Typed(at, listed, ct) : listed;
    }

    private static async IAsyncEnumerable<StorageObjectInfo> Untyped(IAsyncEnumerable<ListedBlob> listed)
    {
        await foreach (var blob in listed.ConfigureAwait(false))
            yield return new StorageObjectInfo(blob.Key, blob.Size, blob.LastModified, ContentType: null, blob.ETag);
    }

    // The content type of a store whose listing does not state it: Head per item, asked ahead of the caller with at most
    // TypedLookahead in flight. A caller that stops early cancels what is in flight and pays for nothing further.
    private const int TypedLookahead = 8;

    private async IAsyncEnumerable<StorageObjectInfo> Typed(
        Target at,
        IAsyncEnumerable<StorageObjectInfo> listed,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = new Queue<(StorageObjectInfo Item, Task<ObjectStat?> Stat)>();
        try
        {
            await foreach (var item in listed.WithCancellation(ct).ConfigureAwait(false))
            {
                pending.Enqueue((item, Head(at with { Key = at.Store.Names.Key(item.Key) }, stop.Token)));
                if (pending.Count < TypedLookahead) continue;
                var (ready, stat) = pending.Dequeue();
                yield return ready with { ContentType = (await stat.ConfigureAwait(false))?.ContentType };
            }

            while (pending.TryDequeue(out var next))
                yield return next.Item with { ContentType = (await next.Stat.ConfigureAwait(false))?.ContentType };
        }
        finally
        {
            stop.Cancel();
            foreach (var (_, stat) in pending)
            {
                try { await stat.ConfigureAwait(false); }
                catch (Exception) when (stop.IsCancellationRequested) { /* abandoned by a caller that stopped early */ }
            }
        }
    }

    private async IAsyncEnumerable<StorageObjectInfo> List(
        Target at,
        IAsyncEnumerable<StorageObjectInfo> listed,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var items = listed.GetAsyncEnumerator(ct);
        try
        {
            while (true)
            {
                bool more;
                try
                {
                    more = await items.MoveNextAsync();
                }
                catch (Exception failure) when (Classify(at, failure, repeatable: true) is { } classified)
                {
                    // A container that does not exist holds nothing, as a missing object is absent from a listing.
                    if (classified.Kind == AdapterFailureKind.NotFound) yield break;
                    throw classified;
                }

                if (!more) yield break;
                yield return items.Current;
            }
        }
        finally
        {
            await items.DisposeAsync();
        }
    }

    private Task<ObjectStat?> Head(Target at, CancellationToken ct)
        => OrAbsent(at, () => at.Store.Head(at.Container, at.Key, ct), absent: null);

    // Where a store's two ways of reporting absence are made one: a store may return null from Head and false from
    // Delete, or fail with NotFound; the application sees the returned answer either way.
    private static async Task<T> OrAbsent<T>(Target at, Func<Task<T>> call, T absent)
    {
        try
        {
            return await Call(at, call, repeatable: true);
        }
        catch (AdapterFailureException failure) when (failure.Kind == AdapterFailureKind.NotFound)
        {
            return absent;
        }
    }

    // The catalogue follows what the store took; a failure there is the catalogue's to repair, never the caller's.
    private Task Catalogued(Target at, string? contentType, long size, string? hash, WrittenObject written, CancellationToken ct)
        => _catalogue is not null && at.Node is { } node
            ? _catalogue.Written(at.Store, node.Id, at.Container, at.Key, size, contentType, hash, written, ct)
            : Task.CompletedTask;

    private Task Uncatalogued(Target at, CancellationToken ct)
        => _catalogue is not null && at.Node is { } node
            ? _catalogue.Deleted(at.Store, node.Id, at.Container, at.Key, ct)
            : Task.CompletedTask;

    private StorageObject Stored(Target at, string? contentType, long size, string? hashHex, string? etag) => new()
    {
        Id = $"{at.Store.Name}:{at.Container.Logical}:{at.Key}",
        Key = at.Key.Value,
        Name = at.Key.Value,
        ContentType = contentType,
        Size = size,
        ContentHash = hashHex,
        ETag = etag,
        CreatedAt = _time.GetUtcNow(),
        UpdatedAt = null,
        Provider = at.Store.Name,
        Container = at.Container.Logical,
        Tags = null
    };

    // Every store call passes here: what the store throws is classified through its own map. A failure the map does
    // not know, a cancellation, or one already classified (a composite's tier) passes unchanged.
    private static async Task<T> Call<T>(Target at, Func<Task<T>> call, bool repeatable)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (Exception failure) when (Classify(at, failure, repeatable) is { } classified)
        {
            throw classified;
        }
    }

    private static async Task Call(Target at, Func<Task> call, bool repeatable)
    {
        try
        {
            await call().ConfigureAwait(false);
        }
        catch (Exception failure) when (Classify(at, failure, repeatable) is { } classified)
        {
            throw classified;
        }
    }

    private static AdapterFailureException? Classify(Target at, Exception failure, bool repeatable)
    {
        if (failure is OperationCanceledException or AdapterFailureException) return null;
        var meaning = at.Store.Failures.Classify(failure, out var nativeCode);
        if (meaning.Kind == AdapterFailureKind.Unknown) return null;

        var what = meaning.Kind == AdapterFailureKind.NotFound
            ? $"'{at.Key}' in container '{at.Container.Logical}' does not exist on store '{at.Store.Name}'."
            : $"Store '{at.Store.Name}' refused a call on '{at.Key}' in container '{at.Container.Logical}' ({meaning.Kind}).";
        return Failure(at, meaning, nativeCode, repeatable, what, failure);
    }

    private static AdapterFailureException Failure(
        Target at,
        FailureMeaning meaning,
        string? nativeCode,
        bool repeatable,
        string message,
        Exception? inner = null)
    {
        var retrySafe = repeatable && meaning.Kind is AdapterFailureKind.Unreachable or AdapterFailureKind.Timeout
            or AdapterFailureKind.RateLimited or AdapterFailureKind.Overloaded or AdapterFailureKind.Transient;
        return new AdapterFailureException(meaning, nativeCode, retrySafe, message, innerException: inner);
    }

    // The store signs only within its own bounds; an expiry outside them is refused before any URL exists.
    private static TimeSpan Bounded(IPresignOperations presign, TimeSpan expiry)
    {
        if (expiry < presign.MinExpiry || expiry > presign.MaxExpiry)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expiry),
                expiry,
                $"A presigned URL expires between {presign.MinExpiry} and {presign.MaxExpiry} on this store.");
        }

        return expiry;
    }

    // A native operation nothing can stand in for: the correction names the profiles whose store has it.
    private NotSupportedException Absent<TCapability>(string profile, IBlobStore provider, string what)
        where TCapability : class
    {
        var having = _routing.Routes
            .Where(static route => route.Binding.Get<TCapability>() is not null)
            .Select(static route => route.Name)
            .ToArray();
        var correction = having.Length == 0
            ? $"No configured profile's store offers {what}; reference a store that does."
            : $"Use a profile whose store offers it: {string.Join(", ", having)}.";
        return new NotSupportedException(
            $"Storage profile '{(string.IsNullOrWhiteSpace(profile) ? _routing.DefaultProfile : profile)}' uses store " +
            $"'{provider.Name}', which does not offer {what}. {correction}");
    }

    // The names are built once per call, through the elected store's grammar, before the store sees them.
    private Target Resolve(string? profile, string? container, string? key)
    {
        var (route, resolved) = _routing.Resolve(profile, container);
        var names = route.Provider.Names;
        return new Target(
            route.Provider,
            route.Binding,
            names.Container(resolved),
            key is null ? default : names.Key(key),
            route.Node);
    }

    // P1 before a write: the target's container exists, or is created where the provisioning gate allows.
    private ValueTask Provisioned(Target at, CancellationToken ct)
        => at.Node is null || _routing.Nodes is not { } nodes ? ValueTask.CompletedTask : nodes.Provision(at.Node, at.Container, ct);

    private readonly record struct Target(
        IBlobStore Store,
        CapabilityBinding Binding,
        ContainerName Container,
        ObjectKey Key,
        Koan.Core.Nodes.AdapterNode? Node);
}
