using Koan.Storage.Streams;
using System.Runtime.CompilerServices;
using Koan.Core.Failures;
using Koan.Storage.Abstractions;

namespace Koan.Storage.Connector.S3.Tests;

/// <summary>
/// The S3 store driven by plain names, each built through the store's own <see cref="S3StorageProvider.Names"/> as the
/// layer builds them, so the S3-only specs read as they did before names became values. A missing object reads as the
/// layer reads it: <see cref="Head"/> is null. A write first makes its bucket as the layer's provisioning step does
/// outside Production, once per store and bucket.
/// </summary>
internal static class S3StoreByName
{
    private static readonly ConditionalWeakTable<S3StorageProvider, HashSet<string>> Provisioned = new();

    public static async Task Write(this S3StorageProvider store, string container, string key, Stream content, string? contentType, CancellationToken ct = default)
    {
        var bucket = store.Names.Container(container);
        var known = Provisioned.GetOrCreateValue(store);
        bool fresh;
        lock (known) fresh = !known.Contains(bucket.Value);
        if (fresh)
        {
            if (!await store.ContainerExists(bucket, ct)) await store.CreateContainer(bucket, ct);
            lock (known) known.Add(bucket.Value);
        }

        await using var hashed = new HashedContent(content);
        await store.Write(bucket, store.Names.Key(key), hashed, contentType, ct);
    }

    public static Task<Stream> OpenRead(this S3StorageProvider store, string container, string key)
        => store.OpenRead(store.Names.Container(container), store.Names.Key(key));

    public static async Task<ObjectStat?> Head(this S3StorageProvider store, string container, string key)
    {
        try
        {
            return await store.Head(store.Names.Container(container), store.Names.Key(key));
        }
        catch (Exception failure) when (store.Failures.Classify(failure, out _).Kind == AdapterFailureKind.NotFound)
        {
            return null;
        }
    }

    public static Task<bool> Delete(this S3StorageProvider store, string container, string key)
        => store.Delete(store.Names.Container(container), store.Names.Key(key));

    public static Task<bool> Copy(this S3StorageProvider store, string sourceContainer, string sourceKey, string targetContainer, string targetKey)
        => store.Copy(store.Names.Container(sourceContainer), store.Names.Key(sourceKey), store.Names.Container(targetContainer), store.Names.Key(targetKey));

    public static IAsyncEnumerable<ListedBlob> ListObjects(this S3StorageProvider store, string container, string? prefix)
        => store.ListObjects(store.Names.Container(container), prefix);

    public static Task<Uri> PresignRead(this S3StorageProvider store, string container, string key, TimeSpan expiry)
        => store.PresignRead(store.Names.Container(container), store.Names.Key(key), expiry);

    public static Task<Uri> PresignWrite(this S3StorageProvider store, string container, string key, TimeSpan expiry, string? contentType = null)
        => store.PresignWrite(store.Names.Container(container), store.Names.Key(key), expiry, contentType);
}
