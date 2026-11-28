using System.Security.Cryptography;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Media;
using Koan.Media.Abstractions.Model;
using Koan.Storage;
using Koan.Storage.Abstractions;
using Koan.Storage.Model;

namespace Koan.Media
{
    /// <summary>Base model for media with first-class static extensions, layered over <see cref="StorageEntity"/> for placement/URLs.</summary>
    public abstract class MediaEntity : StorageEntity, IMediaObject
    {
        // Media graph and semantics
        public string? SourceMediaId { get; protected internal set; }
        public string? RelationshipType { get; protected internal set; }
        public string? DerivationKey { get; protected internal set; }

        // Common convenience pointers (optional for derived types)
        public string? ThumbnailMediaId { get; protected internal set; }

        /// <summary>Presigned read URL or routed media URL for this media object.</summary>
        public Task<Uri> Url(TimeSpan? ttl = null, CancellationToken ct = default)
            => MediaEntityExtensions.Url(this, ttl, ct);

        /// <summary>Routed media URL for this media object with an optional transform recipe.</summary>
        public Task<Uri> Url(string? recipe, TimeSpan? ttl = null, CancellationToken ct = default)
            => MediaEntityExtensions.Url(this, recipe, ttl, ct);

        internal static async Task<TEntity> UploadCore<TEntity>(Stream content, string name, string? contentType = null, IReadOnlyDictionary<string, string>? tags = null, CancellationToken ct = default)
            where TEntity : MediaEntity, new()
        {
            var ent = await OnboardCore<TEntity>(name, content, contentType, ct);
            if (tags is not null)
            {
                ent.Tags = tags;
            }
            await ent.Save(ct);
            return ent;
        }

        internal static async Task<TEntity> StoreCore<TEntity>(byte[] bytes, string? name = null, string? contentType = null, IReadOnlyDictionary<string, string>? tags = null, CancellationToken ct = default)
            where TEntity : MediaEntity, new()
        {
            if (bytes is null) throw new ArgumentNullException(nameof(bytes));

            var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

            var existing = (await Data<TEntity, string>.Query(e => e.Key == sha, ct)).FirstOrDefault();
            if (existing is not null) return existing;

            using var stream = new MemoryStream(bytes);
            var entity = await UploadCore<TEntity>(stream, sha, contentType, tags, ct);
            if (!string.IsNullOrEmpty(name) && !string.Equals(entity.Name, name, StringComparison.Ordinal))
            {
                entity.Name = name;
                await entity.Save(ct);
            }
            return entity;
        }

        internal static TEntity MediaRefCore<TEntity>(string key)
            where TEntity : MediaEntity, new()
            => RefCore<TEntity>(key);
    }
}

namespace Koan.Data.Core.Model
{
    /// <summary>C# 14 static media operations for every <see cref="MediaEntity"/> subtype.</summary>
    public static class MediaEntityModelExtensions
    {
        extension<TEntity>(TEntity) where TEntity : MediaEntity, new()
        {
            // Upload writes the stream under the caller-supplied name; Store derives a content-addressable
            // SHA-256 key from the bytes and dedupes against existing rows. Use Upload when the caller owns
            // the naming convention (e.g. {parentId}_thumb.jpg variants); use Store for opaque content with
            // built-in dedup.
            public static Task<TEntity> Upload(Stream content, string name, string? contentType = null, IReadOnlyDictionary<string, string>? tags = null, CancellationToken ct = default)
                => MediaEntity.UploadCore<TEntity>(content, name, contentType, tags, ct);

            /// <summary>
            /// Content-addressable upload with automatic dedup. Computes SHA-256 of <paramref name="bytes"/>;
            /// if an entity row already exists with that SHA as its storage key, returns it without writing.
            /// Otherwise uploads with the SHA as the storage key, persists the entity row, and returns it.
            /// Re-running with identical content is an idempotent no-op.
            /// </summary>
            public static Task<TEntity> Store(byte[] bytes, string? name = null, string? contentType = null, IReadOnlyDictionary<string, string>? tags = null, CancellationToken ct = default)
                => MediaEntity.StoreCore<TEntity>(bytes, name, contentType, tags, ct);

            /// <summary>
            /// Stream overload of <see cref="Store(byte[], string?, string?, IReadOnlyDictionary{string, string}?, CancellationToken)"/>.
            /// Buffers the stream into memory to compute the SHA-256 digest; for very large payloads
            /// prefer reading the bytes once and calling the <c>byte[]</c> overload to avoid double buffering.
            /// </summary>
            public static async Task<TEntity> Store(Stream content, string? name = null, string? contentType = null, IReadOnlyDictionary<string, string>? tags = null, CancellationToken ct = default)
            {
                if (content is null) throw new ArgumentNullException(nameof(content));

                byte[] bytes;
                if (content is MemoryStream ms && ms.CanSeek)
                {
                    bytes = ms.ToArray();
                }
                else
                {
                    using var buf = new MemoryStream();
                    await content.CopyToAsync(buf, ct);
                    bytes = buf.ToArray();
                }
                return await MediaEntity.StoreCore<TEntity>(bytes, name, contentType, tags, ct);
            }

            /// <summary>Presigned read URL or routed media URL for the media object identified by <paramref name="key"/>.</summary>
            public static async Task<Uri> Url(string key, TimeSpan? ttl = null, CancellationToken ct = default)
                => await MediaEntityExtensions.Url<TEntity>(key, ttl, ct);

            /// <summary>Routed media URL for the media object identified by <paramref name="key"/> with an optional transform recipe.</summary>
            public static async Task<Uri> Url(string key, string? recipe, TimeSpan? ttl = null, CancellationToken ct = default)
                => await MediaEntityExtensions.Url<TEntity>(key, recipe, ttl, ct);
        }
    }
}
