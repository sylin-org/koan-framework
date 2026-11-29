using Koan.Core.Hosting.App;
using Koan.Storage.Abstractions;
using Koan.Storage.Model;
using SkiaSharp;

namespace Koan.Media;

/// <summary>
/// Owned media reference value-object extending <see cref="BlobRef"/> with probed image dimensions
/// and presign-or-route <see cref="Url"/> generation.
/// </summary>
public record MediaRef : BlobRef
{
    public int Width { get; set; }
    public int Height { get; set; }

    public async Task<Uri> Url(string? recipe = null, TimeSpan? ttl = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(recipe)
            && AppHost.Current?.GetService(typeof(IStorageService)) is IStorageService storage)
        {
            var presigned = await storage
                .TryPresignRead("", Container ?? "", Key, ttl ?? TimeSpan.FromMinutes(15), ct)
                .ConfigureAwait(false);
            if (presigned is not null) return presigned;
        }

        var path = string.IsNullOrWhiteSpace(recipe)
            ? $"/media/ref/{Uri.EscapeDataString(Key)}"
            : $"/media/ref/{Uri.EscapeDataString(Key)}/{Uri.EscapeDataString(recipe)}";

        if (!string.IsNullOrWhiteSpace(Container))
        {
            path = $"{path}?container={Uri.EscapeDataString(Container)}";
        }

        return new Uri(path, UriKind.Relative);
    }

    public static Task<MediaRef> Upload(
        Stream content,
        string fileName,
        string? contentType = null,
        string? container = null,
        CancellationToken ct = default)
        => UploadCore(ownerType: null, content, fileName, contentType, container, ct);

    public static async Task<MediaRef> Upload(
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
        return await UploadCore(ownerType: null, ms, fileName, contentType, container, ct).ConfigureAwait(false);
    }

    public static Task<MediaRef> Upload<TOwner>(
        Stream content,
        string fileName,
        string? contentType = null,
        string? container = null,
        CancellationToken ct = default)
        => UploadCore(typeof(TOwner), content, fileName, contentType, container, ct);

    public static async Task<MediaRef> Upload<TOwner>(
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
        return await UploadCore(typeof(TOwner), ms, fileName, contentType, container, ct).ConfigureAwait(false);
    }

    private static async Task<MediaRef> UploadCore(
        Type? ownerType,
        Stream content,
        string fileName,
        string? contentType,
        string? container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        MemoryStream? buffered = null;
        Stream uploadStream = content;
        long startPosition = 0;

        if (!content.CanSeek)
        {
            buffered = new MemoryStream();
            await content.CopyToAsync(buffered, ct).ConfigureAwait(false);
            buffered.Position = 0;
            uploadStream = buffered;
        }
        else
        {
            try { startPosition = content.Position; }
            catch (NotSupportedException) { startPosition = 0; }
        }

        try
        {
            var (width, height) = ProbeDimensions(uploadStream);

            if (uploadStream.CanSeek)
            {
                uploadStream.Seek(startPosition, SeekOrigin.Begin);
            }

            var (logicalKey, safeName, obj) = await StoreObjectCore(
                ownerType,
                uploadStream,
                fileName,
                contentType,
                container,
                ct).ConfigureAwait(false);

            return new MediaRef
            {
                Key = logicalKey,
                Name = safeName,
                ContentType = obj.ContentType ?? contentType,
                Size = obj.Size,
                ContentHash = obj.ContentHash,
                Provider = obj.Provider,
                Container = obj.Container,
                Width = width,
                Height = height
            };
        }
        finally
        {
            if (buffered is not null)
                await buffered.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static (int Width, int Height) ProbeDimensions(Stream stream)
    {
        try
        {
            using var managed = new SKManagedStream(stream, false);
            using var codec = SKCodec.Create(managed);
            if (codec is { Info: { Width: > 0, Height: > 0 } info })
                return (info.Width, info.Height);
        }
        catch
        {
            // Best-effort probe; non-image or unrecognized payloads still store as MediaRef with 0x0.
        }

        return (0, 0);
    }
}
