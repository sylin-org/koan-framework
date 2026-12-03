using Koan.Core.Capabilities;
using Koan.Core.Failures;
using Koan.Storage.Abstractions;
using Koan.Storage.Routing;
using Koan.Storage.Streams;

namespace Koan.Storage;

using Microsoft.Extensions.Logging;
using System.Security.Cryptography;

internal sealed class StorageService : IStorageService
{
    private readonly ILogger<StorageService> _logger;
    private readonly StorageRoutingPlan _routing;

    public StorageService(
        ILogger<StorageService> logger,
        StorageRoutingPlan routing)
    {
        _logger = logger;
        _routing = routing;
    }

    public async Task<StorageObject> Put(string profile, string container, string key, Stream content, string? contentType, CancellationToken ct = default)
    {
        var at = Resolve(profile, container, key);

        // Compute hash and size while preserving original stream semantics.
        // - If seekable: hash by reading to end and then reset position; write original stream to provider.
        // - If non-seekable: buffer it once, bounded (memory, then a temporary file), hashing as it is read.
        string? hashHex = null;
        long size = 0;
        bool wasSeekable = content.CanSeek;

        if (content.CanSeek)
        {
            long originalPos = 0;
            // NotSupportedException only: a stream may expose CanSeek=true yet not back Position
            // (capability probe). Any other failure is a real I/O error and must surface.
            try { originalPos = content.Position; } catch (NotSupportedException) { originalPos = 0; }

            using (var sha = SHA256.Create())
            {
                var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(81920);
                try
                {
                    int read;
                    while ((read = await content.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
                    {
                        sha.TransformBlock(buffer, 0, read, null, 0);
                    }
                    sha.TransformFinalBlock([], 0, 0);
                    hashHex = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
                }
                finally
                {
                    System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
                }
            }

            // Reset to original position for provider write
            if (content.CanSeek)
                content.Seek(originalPos, SeekOrigin.Begin);

            // Determine size if available. NotSupportedException only: length is a stream
            // capability that may be absent; a best-effort stat below recovers the real size.
            try { size = content.Length - originalPos; } catch (NotSupportedException) { size = 0; }

            await Call(at, () => at.Store.Write(at.Container, at.Key, content, contentType, ct), repeatable: false);
        }
        else
        {
            var buffered = await BlobStreams.Buffer(content, ct);
            await using (buffered.Content)
            {
                hashHex = buffered.Sha256;
                // Intentionally keep reported size as 0 for non-seekable uploads (contract: size unknown)
                // Tests assert this behavior. We still write the full buffered content.
                size = 0;
                await Call(at, () => at.Store.Write(at.Container, at.Key, buffered.Content, contentType, ct), repeatable: false);
            }
        }

        // If seekable and size could not be determined, attempt best-effort stat.
        // For non-seekable uploads we intentionally leave size as 0.
        if (wasSeekable && size == 0)
        {
            var stat = await Head(at, ct);
            if (stat?.Length is long len) size = len;
        }

        return Stored(at, contentType, size, hashHex);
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
        try
        {
            return await Call(at, () => at.Store.Delete(at.Container, at.Key, ct), repeatable: true);
        }
        catch (AdapterFailureException failure) when (failure.Kind == AdapterFailureKind.NotFound)
        {
            return false;
        }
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
            var ok = await Call(src, () => ssc.Copy(src.Container, src.Key, dst.Container, dst.Key, ct), repeatable: true);
            if (ok)
            {
                if (deleteSource && src.Container != dst.Container)
                    await Call(src, () => src.Store.Delete(src.Container, src.Key, ct), repeatable: true);
                var stat = await Head(dst, ct);
                return Stored(dst, stat?.ContentType, stat?.Length ?? 0, hashHex: null);
            }
        }

        // Stream copy fallback
        await using var read = await Call(src, () => src.Store.OpenRead(src.Container, src.Key, ct), repeatable: true);
        var obj = await Put(targetProfile, dst.Container.Logical, key, read, null, ct);
        if (deleteSource)
            await Call(src, () => src.Store.Delete(src.Container, src.Key, ct), repeatable: true);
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

    public IAsyncEnumerable<StorageObjectInfo> ListObjects(string profile, string container, string? prefix = null, CancellationToken ct = default)
    {
        var at = Resolve(profile, container, key: null);
        var list = at.Binding.Get<IListOperations>() ?? throw Absent<IListOperations>(profile, at.Store, "a listing");
        return List(at, list, prefix, ct);
    }

    private async IAsyncEnumerable<StorageObjectInfo> List(
        Target at,
        IListOperations list,
        string? prefix,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var items = list.ListObjects(at.Container, prefix, ct).GetAsyncEnumerator(ct);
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

    private async Task<ObjectStat?> Head(Target at, CancellationToken ct)
    {
        try
        {
            return await Call(at, () => at.Store.Head(at.Container, at.Key, ct), repeatable: true);
        }
        catch (AdapterFailureException failure) when (failure.Kind == AdapterFailureKind.NotFound)
        {
            return null;
        }
    }

    private static StorageObject Stored(Target at, string? contentType, long size, string? hashHex) => new()
    {
        Id = $"{at.Store.Name}:{at.Container.Logical}:{at.Key}",
        Key = at.Key.Value,
        Name = at.Key.Value,
        ContentType = contentType,
        Size = size,
        ContentHash = hashHex,
        CreatedAt = DateTimeOffset.UtcNow,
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
            key is null ? default : names.Key(key));
    }

    private readonly record struct Target(IBlobStore Store, CapabilityBinding Binding, ContainerName Container, ObjectKey Key);
}
