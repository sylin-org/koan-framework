using Koan.Data.Core;
using Koan.Media.Abstractions.Recipes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Koan.Media.Web.Routing;

/// <summary>
/// The default <see cref="IMediaSource"/> for a <see cref="MediaEntity"/>-derived
/// content type. Resolves media ids through the entity layer (<c>Data&lt;TEntity, string&gt;.Get</c>)
/// so active read predicates (tenant isolation and Web-contributed context) apply structurally.
/// </summary>
/// <typeparam name="TEntity">The app's <see cref="MediaEntity"/>-derived content type.</typeparam>
public class MediaEntitySource<TEntity> : IMediaSource
    where TEntity : MediaEntity
{
    /// <inheritdoc />
    public async Task<MediaSourceHead?> HeadAsync(string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;

        var entity = await Data<TEntity, string>.Get(id, ct).ConfigureAwait(false);
        if (entity is null) return null;

        long? contentLength = entity.Size > 0 ? entity.Size : null;
        var contentType = string.IsNullOrEmpty(entity.ContentType) ? null : entity.ContentType;
        DateTimeOffset? lastModified = entity.UpdatedAt ?? (entity.CreatedAt != default ? entity.CreatedAt : null);

        if (!contentLength.HasValue || string.IsNullOrEmpty(contentType))
        {
            var stat = await entity.Head(ct).ConfigureAwait(false);
            if (stat is not null)
            {
                contentLength ??= stat.Length;
                if (string.IsNullOrEmpty(contentType) && !string.IsNullOrEmpty(stat.ContentType))
                    contentType = stat.ContentType;
                lastModified ??= stat.LastModified;
            }
        }

        var hash = !string.IsNullOrEmpty(entity.ContentHash) ? entity.ContentHash!
                 : !string.IsNullOrEmpty(entity.Key) ? entity.Key!
                 : id;

        return new MediaSourceHead(
            Id: id,
            ContentHashHex: hash,
            LastModified: lastModified,
            ContentType: string.IsNullOrEmpty(contentType) ? "application/octet-stream" : contentType,
            ContentLength: contentLength);
    }

    /// <inheritdoc />
    public async Task<MediaSourceHandle?> OpenAsync(string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;

        var entity = await Data<TEntity, string>.Get(id, ct).ConfigureAwait(false);
        if (entity is null) return null;

        var bytes = await entity.OpenRead(ct).ConfigureAwait(false);

        var hash = !string.IsNullOrEmpty(entity.ContentHash) ? entity.ContentHash!
                 : !string.IsNullOrEmpty(entity.Key) ? entity.Key!
                 : id;

        return new MediaSourceHandle(
            Id: id,
            Bytes: bytes,
            ContentHashHex: hash,
            LastModified: entity.UpdatedAt ?? entity.CreatedAt,
            ContentType: string.IsNullOrEmpty(entity.ContentType) ? "application/octet-stream" : entity.ContentType!);
    }

    /// <inheritdoc />
    public Task<MediaDerivationHead?> HeadDerivationAsync(
        string sourceId, string recipeFingerprint, CancellationToken ct = default)
        => MediaDerivationStore.HeadAsync(sourceId, recipeFingerprint, ct);

    /// <inheritdoc />
    public Task<MediaDerivationHandle?> OpenDerivationAsync(
        string sourceId, string recipeFingerprint, CancellationToken ct = default)
        => MediaDerivationStore.OpenAsync(sourceId, recipeFingerprint, ct);

    /// <inheritdoc />
    public Task TryStoreDerivationAsync(
        string sourceId, string recipeFingerprint, MediaOutput output,
        string? recipeName, string? recipeVersion, CancellationToken ct = default)
        => MediaDerivationStore.TryStoreAsync(sourceId, recipeFingerprint, output, recipeName, recipeVersion, ct);
}

/// <summary>Describes one registered media source participating in <see cref="IMediaSourceResolver"/>.</summary>
public sealed class MediaSourceRegistration
{
    public MediaSourceRegistration(
        string name,
        Type? entityType,
        Func<IServiceProvider, IMediaSource> factory,
        bool isExplicit = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        EntityType = entityType;
        Factory = factory ?? throw new ArgumentNullException(nameof(factory));
        IsExplicit = isExplicit;
    }

    public string Name { get; }
    public Type? EntityType { get; }
    public Func<IServiceProvider, IMediaSource> Factory { get; }
    public bool IsExplicit { get; }
}

/// <summary>Resolves registered <see cref="IMediaSource"/> instances by source name or <see cref="MediaEntity"/> CLR type.</summary>
public interface IMediaSourceResolver
{
    IReadOnlyList<MediaSourceRegistration> Registrations { get; }
    IMediaSource? Resolve(string name);
    IMediaSource? ResolveForEntity(Type entityType);
}

internal sealed class MediaSourceResolver : IMediaSourceResolver
{
    private readonly IServiceProvider _services;
    private readonly MediaSourceRegistration[] _registrations;

    public MediaSourceResolver(IServiceProvider services, IEnumerable<MediaSourceRegistration> registrations)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _registrations = registrations?.ToArray() ?? [];
    }

    public IReadOnlyList<MediaSourceRegistration> Registrations => _registrations;

    public IMediaSource? Resolve(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        for (var i = 0; i < _registrations.Length; i++)
        {
            if (string.Equals(_registrations[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return _registrations[i].Factory(_services);
        }

        for (var i = 0; i < _registrations.Length; i++)
        {
            if (_registrations[i].EntityType is { FullName: { } fullName }
                && string.Equals(fullName, name, StringComparison.OrdinalIgnoreCase))
                return _registrations[i].Factory(_services);
        }

        return null;
    }

    public IMediaSource? ResolveForEntity(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        for (var i = 0; i < _registrations.Length; i++)
        {
            if (_registrations[i].EntityType == entityType)
                return _registrations[i].Factory(_services);
        }

        return null;
    }
}

internal sealed class CompositeMediaSource : IMediaSource
{
    private readonly IServiceProvider _services;
    private readonly IMediaSourceResolver _resolver;

    public CompositeMediaSource(IServiceProvider services, IMediaSourceResolver resolver)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
    }

    public async Task<MediaSourceHead?> HeadAsync(string id, CancellationToken ct = default)
    {
        foreach (var reg in _resolver.Registrations)
        {
            var source = reg.Factory(_services);
            var head = await source.HeadAsync(id, ct).ConfigureAwait(false);
            if (head is not null) return head;
        }

        return null;
    }

    public async Task<MediaSourceHandle?> OpenAsync(string id, CancellationToken ct = default)
    {
        foreach (var reg in _resolver.Registrations)
        {
            var source = reg.Factory(_services);
            var handle = await source.OpenAsync(id, ct).ConfigureAwait(false);
            if (handle is not null) return handle;
        }

        return null;
    }

    public async Task<MediaDerivationHead?> HeadDerivationAsync(
        string sourceId,
        string recipeFingerprint,
        CancellationToken ct = default)
    {
        foreach (var reg in _resolver.Registrations)
        {
            var source = reg.Factory(_services);
            var head = await source.HeadDerivationAsync(sourceId, recipeFingerprint, ct).ConfigureAwait(false);
            if (head is not null) return head;
        }

        return null;
    }

    public async Task<MediaDerivationHandle?> OpenDerivationAsync(
        string sourceId,
        string recipeFingerprint,
        CancellationToken ct = default)
    {
        foreach (var reg in _resolver.Registrations)
        {
            var source = reg.Factory(_services);
            var handle = await source.OpenDerivationAsync(sourceId, recipeFingerprint, ct).ConfigureAwait(false);
            if (handle is not null) return handle;
        }

        return null;
    }

    public async Task TryStoreDerivationAsync(
        string sourceId,
        string recipeFingerprint,
        MediaOutput output,
        string? recipeName,
        string? recipeVersion,
        CancellationToken ct = default)
    {
        foreach (var reg in _resolver.Registrations)
        {
            var source = reg.Factory(_services);
            if (await source.HeadAsync(sourceId, ct).ConfigureAwait(false) is not null)
            {
                await source.TryStoreDerivationAsync(sourceId, recipeFingerprint, output, recipeName, recipeVersion, ct)
                    .ConfigureAwait(false);
                return;
            }
        }

        if (_resolver.Registrations.Count > 0)
        {
            var fallback = _resolver.Registrations[0].Factory(_services);
            await fallback.TryStoreDerivationAsync(sourceId, recipeFingerprint, output, recipeName, recipeVersion, ct)
                .ConfigureAwait(false);
        }
    }
}

/// <summary>Registration verbs for additive multi-source media serving.</summary>
public static class MediaSourceServiceCollectionExtensions
{
    /// <summary>
    /// Registers <typeparamref name="TEntity"/> additively as a media source for <c>/media/{id}</c>
    /// and <c>/media/source/{source}/{id}</c> without clobbering previously registered sources.
    /// </summary>
    public static IServiceCollection AddMediaSource<TEntity>(this IServiceCollection services, string? name = null)
        where TEntity : MediaEntity
    {
        ArgumentNullException.ThrowIfNull(services);

        var sourceName = string.IsNullOrWhiteSpace(name) ? typeof(TEntity).Name : name.Trim();
        services.TryAddSingleton<MediaEntitySource<TEntity>>();

        var alreadyRegistered = services.Any(d =>
            d.ServiceType == typeof(MediaSourceRegistration)
            && d.ImplementationInstance is MediaSourceRegistration reg
            && reg.EntityType == typeof(TEntity)
            && string.Equals(reg.Name, sourceName, StringComparison.OrdinalIgnoreCase));

        if (!alreadyRegistered)
        {
            services.AddSingleton(new MediaSourceRegistration(
                sourceName,
                typeof(TEntity),
                static sp => sp.GetRequiredService<MediaEntitySource<TEntity>>(),
                isExplicit: true));
        }

        EnsureMultiSourceInfrastructure(services);
        return services;
    }

    internal static void EnsureMultiSourceInfrastructure(IServiceCollection services)
    {
        services.TryAddSingleton<MediaRefSource>();
        services.TryAddSingleton<IMediaSourceResolver, MediaSourceResolver>();
        services.TryAddSingleton<IMediaUrlFormatter, MediaWebUrlFormatter>();

        var registrationCount = services.Count(static d => d.ServiceType == typeof(MediaSourceRegistration));
        var existing = services.FirstOrDefault(static d => d.ServiceType == typeof(IMediaSource));
        if (existing is null)
        {
            services.AddSingleton<IMediaSource, CompositeMediaSource>();
        }
        else if (registrationCount > 1 && IsSingleEntitySourceDescriptor(existing))
        {
            services.Replace(ServiceDescriptor.Singleton<IMediaSource, CompositeMediaSource>());
        }
    }

    private static bool IsSingleEntitySourceDescriptor(ServiceDescriptor descriptor)
    {
        var type = descriptor.ImplementationType ?? descriptor.ImplementationInstance?.GetType();
        return type is not null && type.IsGenericType && type.GetGenericTypeDefinition() == typeof(MediaEntitySource<>);
    }
}
