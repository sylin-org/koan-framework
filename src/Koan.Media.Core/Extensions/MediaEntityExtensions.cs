using Koan.Core.Hosting.App;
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
        private static IStorageService? TryStorage()
            => AppHost.Current?.GetService(typeof(IStorageService)) as IStorageService;

        // Url helper - presigned when supported and no transform recipe is requested; falls back to a routed fetch URL.
        public static Task<Uri> Url<TEntity>(TEntity media, TimeSpan? ttl = null, CancellationToken ct = default)
            where TEntity : class, IMediaObject
            => Url(media, recipe: null, ttl, ct);

        public static async Task<Uri> Url<TEntity>(TEntity media, string? recipe, TimeSpan? ttl = null, CancellationToken ct = default)
            where TEntity : class, IMediaObject
        {
            ArgumentNullException.ThrowIfNull(media);

            // STOR-0011: declare the concrete type so the decorator composes this media's data-axis particle into the
            // presigned key (a presigned URL must address only the caller-scope's blob) and runs the guard.
            var runtimeType = media.GetType();
            if (string.IsNullOrWhiteSpace(recipe) && TryStorage() is { } storage)
            {
                using var _scope = Koan.Storage.Keys.StorageScope.For(runtimeType);
                var (profile, container) = ResolveBinding(runtimeType, media.Container);
                var presigned = await storage
                    .TryPresignRead(profile, container!, media.Key, ttl ?? TimeSpan.FromMinutes(15), ct)
                    .ConfigureAwait(false);
                if (presigned is not null)
                    return presigned;
            }

            return FormatRouteUrl(runtimeType, media.Id, recipe);
        }

        // Explicit generic static helpers for callers passing TEntity explicitly: MediaEntityExtensions.Url<Photo>(key, ...)
        public static Task<Uri> Url<TEntity>(string key, TimeSpan? ttl = null, CancellationToken ct = default)
            where TEntity : MediaEntity, new()
            => Url<TEntity>(key, recipe: null, ttl, ct);

        public static async Task<Uri> Url<TEntity>(string key, string? recipe, TimeSpan? ttl = null, CancellationToken ct = default)
            where TEntity : MediaEntity, new()
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);

            if (string.IsNullOrWhiteSpace(recipe) && TryStorage() is { } storage)
            {
                using var _scope = Koan.Storage.Keys.StorageScope.For(typeof(TEntity));
                var (profile, container) = ResolveBinding(typeof(TEntity), instanceContainer: null);
                var presigned = await storage
                    .TryPresignRead(profile, container!, key, ttl ?? TimeSpan.FromMinutes(15), ct)
                    .ConfigureAwait(false);
                if (presigned is not null)
                    return presigned;
            }

            return FormatRouteUrl(typeof(TEntity), key, recipe);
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

        private static Uri FormatRouteUrl(Type entityType, string id, string? recipe)
        {
            if (AppHost.Current?.GetService(typeof(IMediaUrlFormatter)) is IMediaUrlFormatter formatter)
            {
                return formatter.FormatUrl(entityType, id, recipe);
            }

            var path = string.IsNullOrWhiteSpace(recipe)
                ? $"/media/{Uri.EscapeDataString(id)}"
                : $"/media/{Uri.EscapeDataString(id)}/{Uri.EscapeDataString(recipe)}";
            return new Uri(path, UriKind.Relative);
        }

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
