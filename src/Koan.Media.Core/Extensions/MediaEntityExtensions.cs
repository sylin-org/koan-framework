using Koan.Media;
using Koan.Media.Abstractions.Model;
using Koan.Storage;
using Koan.Storage.Abstractions;
using Koan.Storage.Model;

namespace Koan.Media.Core.Extensions
{
    internal static class MediaExtensionsNamespaceMarker;
}

namespace Koan.Data.Core.Model
{
    public static class MediaEntityExtensions
    {
        private static IStorageService Storage()
            => Koan.Core.Hosting.App.AppHost.Current?.GetService(typeof(IStorageService)) as IStorageService
               ?? throw new InvalidOperationException("IStorageService not available");

        // Url helper - presigned when supported; falls back to a routed fetch URL (left to Web layer later)
        public static async Task<Uri> Url<TEntity>(this TEntity media, TimeSpan? ttl = null, CancellationToken ct = default)
            where TEntity : class, IMediaObject
        {
            // STOR-0011: declare the concrete type so the decorator composes this media's data-axis particle into the
            // presigned key (a presigned URL must address only the caller-scope's blob) and runs the guard.
            var runtimeType = media.GetType();
            using var _scope = Koan.Storage.Keys.StorageScope.For(runtimeType);
            var (profile, container) = ResolveBinding(runtimeType, media.Container);
            if (ttl is { } t)
                return await Storage().PresignRead(profile, container!, media.Key, t, ct);
            // MVP: presign required; later add a web route fallback
            return await Storage().PresignRead(profile, container!, media.Key, TimeSpan.FromMinutes(15), ct);
        }

        // Explicit generic static helper for callers passing TEntity explicitly: MediaEntityExtensions.Url<Photo>(key, ...)
        public static async Task<Uri> Url<TEntity>(string key, TimeSpan? ttl = null, CancellationToken ct = default)
            where TEntity : MediaEntity, new()
        {
            var inst = MediaEntity.MediaRefCore<TEntity>(key);
            return await inst.Url(ttl, ct);
        }

        // Explicit generic static helpers for callers forwarding a generic type parameter TEntity
        public static Task<TEntity> Upload<TEntity>(Stream content, string name, string? contentType = null, IReadOnlyDictionary<string, string>? tags = null, CancellationToken ct = default)
            where TEntity : MediaEntity, new()
            => MediaEntity.UploadCore<TEntity>(content, name, contentType, tags, ct);

        public static Task<TEntity> Store<TEntity>(byte[] bytes, string? name = null, string? contentType = null, IReadOnlyDictionary<string, string>? tags = null, CancellationToken ct = default)
            where TEntity : MediaEntity, new()
            => MediaEntity.StoreCore<TEntity>(bytes, name, contentType, tags, ct);

        public static Task<TEntity> Onboard<TEntity>(string name, Stream content, string? contentType = null, CancellationToken ct = default)
            where TEntity : MediaEntity, new()
            => StorageEntity.OnboardCore<TEntity>(name, content, contentType, ct);

        private static (string Profile, string? Container) ResolveBinding(Type entityType, string? instanceContainer)
        {
            var attr = entityType.GetCustomAttributes(typeof(StorageBindingAttribute), inherit: false)
                .OfType<StorageBindingAttribute>().FirstOrDefault();
            var profile = attr?.Profile ?? "";
            var container = instanceContainer ?? attr?.Container ?? "";
            return (profile, container);
        }
    }
}
