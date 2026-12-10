using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Annotations;
using Koan.Storage.Abstractions;
using Koan.Storage.Extensions;
using Koan.Storage.Keys;

namespace Koan.Storage.Model;

/// <summary>
/// Owned value-object reference to a physical blob stored via <see cref="IStorageService"/>.
/// Embed directly on any <c>Entity</c> (singular or in a collection); replaced or removed
/// references are garbage-collected automatically after commit.
/// </summary>
/// <remarks>
/// <see cref="Key"/>, <see cref="Provider"/> and <see cref="Container"/> name the stored object, which clean-up removes,
/// so they are server-owned (SEC-0044): <c>BlobRef.Store</c> mints them, and a request body can only send back the
/// values it read.
/// </remarks>
public record BlobRef
{
    [ServerOwned]
    public string Key { get; set; } = "";
    public string? Name { get; set; }
    public string? ContentType { get; set; }
    public long Size { get; set; }
    public string? ContentHash { get; set; }
    [ServerOwned]
    public string? Provider { get; set; }
    [ServerOwned]
    public string? Container { get; set; }

    protected internal static IStorageService Storage()
        => (AppHost.Current?.GetService(typeof(IStorageService)) as IStorageService)
           ?? throw new InvalidOperationException("IStorageService not available. Ensure AppBootstrapper.InitializeModules() ran and AppHost.Current is set.");

    public Task<Stream> OpenRead(CancellationToken ct = default)
        => Storage().Read("", Container ?? "", Key, ct);

    public Task<byte[]> ReadAllBytes(CancellationToken ct = default)
        => Storage().ReadAllBytes("", Container ?? "", Key, ct);

    public Task<ObjectStat?> Head(CancellationToken ct = default)
        => Storage().Head("", Container ?? "", Key, ct);

    public Task<bool> Delete(CancellationToken ct = default)
        => Storage().Delete("", Container ?? "", Key, ct);

    public static Task<BlobRef> Store(
        Stream content,
        string fileName,
        string? contentType = null,
        string? container = null,
        CancellationToken ct = default)
        => StoreCore(ownerType: null, content, fileName, contentType, container, ct);

    public static async Task<BlobRef> Store(
        ReadOnlyMemory<byte> bytes,
        string fileName,
        string? contentType = null,
        string? container = null,
        CancellationToken ct = default)
    {
        var array = bytes.ToArray();
        // Awaited here on purpose: returning the task would dispose the stream at the first real yield,
        // before a remote provider has read it.
        using var ms = new MemoryStream(array, 0, array.Length, writable: false, publiclyVisible: true);
        return await StoreCore(ownerType: null, ms, fileName, contentType, container, ct).ConfigureAwait(false);
    }

    public static Task<BlobRef> Store<TOwner>(
        Stream content,
        string fileName,
        string? contentType = null,
        string? container = null,
        CancellationToken ct = default)
        => StoreCore(typeof(TOwner), content, fileName, contentType, container, ct);

    public static async Task<BlobRef> Store<TOwner>(
        ReadOnlyMemory<byte> bytes,
        string fileName,
        string? contentType = null,
        string? container = null,
        CancellationToken ct = default)
    {
        var array = bytes.ToArray();
        // Awaited here on purpose: returning the task would dispose the stream at the first real yield,
        // before a remote provider has read it.
        using var ms = new MemoryStream(array, 0, array.Length, writable: false, publiclyVisible: true);
        return await StoreCore(typeof(TOwner), ms, fileName, contentType, container, ct).ConfigureAwait(false);
    }

    internal static async Task<BlobRef> StoreCore(
        Type? ownerType,
        Stream content,
        string fileName,
        string? contentType,
        string? container,
        CancellationToken ct)
    {
        var (logicalKey, safeName, obj) = await StoreObjectCore(ownerType, content, fileName, contentType, container, ct)
            .ConfigureAwait(false);
        return new BlobRef
        {
            Key = logicalKey,
            Name = safeName,
            ContentType = obj.ContentType ?? contentType,
            Size = obj.Size,
            ContentHash = obj.ContentHash,
            Provider = obj.Provider,
            Container = obj.Container
        };
    }

    internal static async Task<(string LogicalKey, string SafeName, StorageObject Stored)> StoreObjectCore(
        Type? ownerType,
        Stream content,
        string fileName,
        string? contentType,
        string? container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var safeName = SanitizeFileName(fileName);
        var logicalKey = $"{Guid.CreateVersion7():N}/{safeName}";

        using var scope = ownerType is not null ? StorageScope.For(ownerType) : null;
        var (profile, targetContainer) = ownerType is not null
            ? StorageEntity.ResolveBinding(ownerType, container)
            : ("", container ?? "");

        var obj = await Storage().Onboard(logicalKey, content, contentType, profile, targetContainer, ct)
            .ConfigureAwait(false);
        return (logicalKey, safeName, obj);
    }

    internal static string SanitizeFileName(string fileName)
    {
        var normalized = fileName.Replace('\\', '/');
        var lastSlash = normalized.LastIndexOf('/');
        var baseName = lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized;
        baseName = baseName.Trim();

        if (string.IsNullOrEmpty(baseName) || baseName is "." or "..")
            return "blob";

        var invalidFileChars = Path.GetInvalidFileNameChars();
        Span<char> buffer = baseName.Length <= 256 ? stackalloc char[baseName.Length] : new char[baseName.Length];
        for (var i = 0; i < baseName.Length; i++)
        {
            var c = baseName[i];
            var invalid = char.IsControl(c)
                || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*'
                || Array.IndexOf(invalidFileChars, c) >= 0;
            buffer[i] = invalid ? '_' : c;
        }

        var result = new string(buffer).Trim();
        return string.IsNullOrEmpty(result) || result is "." or ".." ? "blob" : result;
    }
}
