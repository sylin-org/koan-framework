using Koan.Data.Core;
using Koan.Media.Abstractions.Recipes;
using Koan.Web.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Koan.Media.Web.Routing;

/// <summary>
/// The default <see cref="IMediaSource"/> for a <see cref="MediaEntity"/>-derived
/// content type. Resolves media ids through the entity layer (<c>Data&lt;TEntity, string&gt;.Get</c>)
/// so active read predicates (tenant isolation and Web-contributed context) apply structurally.
///
/// <para>Media delivery is a capability surface: an id gives its content, bounded by the tenant and partition the request
/// runs in. The one exception is a media Entity that itself declares a read restriction (SEC-0043): inside an HTTP request,
/// its bytes, metadata and derivations are served only to a caller the entity gate admits to read that row, a refusal
/// answers as an unknown id, and the response is private. An Entity without such a declaration makes no gate call.</para>
/// </summary>
/// <typeparam name="TEntity">The app's <see cref="MediaEntity"/>-derived content type.</typeparam>
public class MediaEntitySource<TEntity> : IMediaSource
    where TEntity : MediaEntity
{
    private readonly IHttpContextAccessor? _http;
    private readonly EntityReadRestrictions? _restrictions;

    /// <param name="http">The current request, which supplies the caller the gate judges. Outside a request the source is an
    /// ordinary Entity projection: in-process code is trusted.</param>
    /// <param name="restrictions">Answers whether <typeparamref name="TEntity"/> declares a read restriction.</param>
    public MediaEntitySource(IHttpContextAccessor? http = null, EntityReadRestrictions? restrictions = null)
    {
        _http = http;
        _restrictions = restrictions;
    }

    // The request whose caller the entity gate must admit, or false when this Entity serves as an open capability surface
    // (it declares no read restriction) or no request is in flight.
    private bool Gated([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out HttpContext? http)
    {
        http = _http?.HttpContext;
        return http is not null && _restrictions is not null && _restrictions.Declared(typeof(TEntity));
    }

    // The row of id as this caller may read it, and whether the entity gate judged it (its response is then private).
    private async Task<(TEntity? Row, bool Gated)> Read(string id, CancellationToken ct)
    {
        if (!Gated(out var http))
            return (await Data<TEntity, string>.Get(id, ct).ConfigureAwait(false), false);

        var gate = http.RequestServices.GetRequiredService<IEntityGate>();
        var admission = await gate.Admit<TEntity>(http.User, EntityAuthorizeActions.Read, ct).ConfigureAwait(false);
        return admission.Admitted is not { } admitted
            ? (null, true)
            : (await admitted.Get(id, ct).ConfigureAwait(false), true);
    }

    // A derivation is the source row's own, so it is reached only by a caller who reaches the row.
    private async Task<bool> Reaches(string sourceId, CancellationToken ct)
        => !Gated(out _) || (await Read(sourceId, ct).ConfigureAwait(false)).Row is not null;

    /// <inheritdoc />
    public async Task<MediaSourceHead?> Head(string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;

        var (entity, gated) = await Read(id, ct).ConfigureAwait(false);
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
            ContentLength: contentLength,
            Private: gated);
    }

    /// <inheritdoc />
    public async Task<MediaSourceHandle?> Open(string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;

        var (entity, _) = await Read(id, ct).ConfigureAwait(false);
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
    public async Task<MediaDerivationHead?> HeadDerivation(
        string sourceId, string recipeFingerprint, CancellationToken ct = default)
        => await Reaches(sourceId, ct).ConfigureAwait(false)
            ? await MediaDerivationStore.Head(sourceId, recipeFingerprint, ct).ConfigureAwait(false)
            : null;

    /// <inheritdoc />
    public async Task<MediaDerivationHandle?> OpenDerivation(
        string sourceId, string recipeFingerprint, CancellationToken ct = default)
        => await Reaches(sourceId, ct).ConfigureAwait(false)
            ? await MediaDerivationStore.Open(sourceId, recipeFingerprint, ct).ConfigureAwait(false)
            : null;

    /// <inheritdoc />
    public async Task TryStoreDerivation(
        string sourceId, string recipeFingerprint, MediaOutput output,
        string? recipeName, string? recipeVersion, CancellationToken ct = default)
    {
        if (await Reaches(sourceId, ct).ConfigureAwait(false))
            await MediaDerivationStore.TryStore(sourceId, recipeFingerprint, output, recipeName, recipeVersion, ct).ConfigureAwait(false);
    }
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

    public async Task<MediaSourceHead?> Head(string id, CancellationToken ct = default)
    {
        foreach (var reg in _resolver.Registrations)
        {
            var source = reg.Factory(_services);
            var head = await source.Head(id, ct).ConfigureAwait(false);
            if (head is not null) return head;
        }

        return null;
    }

    public async Task<MediaSourceHandle?> Open(string id, CancellationToken ct = default)
    {
        foreach (var reg in _resolver.Registrations)
        {
            var source = reg.Factory(_services);
            var handle = await source.Open(id, ct).ConfigureAwait(false);
            if (handle is not null) return handle;
        }

        return null;
    }

    public async Task<MediaDerivationHead?> HeadDerivation(
        string sourceId,
        string recipeFingerprint,
        CancellationToken ct = default)
    {
        foreach (var reg in _resolver.Registrations)
        {
            var source = reg.Factory(_services);
            var head = await source.HeadDerivation(sourceId, recipeFingerprint, ct).ConfigureAwait(false);
            if (head is not null) return head;
        }

        return null;
    }

    public async Task<MediaDerivationHandle?> OpenDerivation(
        string sourceId,
        string recipeFingerprint,
        CancellationToken ct = default)
    {
        foreach (var reg in _resolver.Registrations)
        {
            var source = reg.Factory(_services);
            var handle = await source.OpenDerivation(sourceId, recipeFingerprint, ct).ConfigureAwait(false);
            if (handle is not null) return handle;
        }

        return null;
    }

    public async Task TryStoreDerivation(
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
            if (await source.Head(sourceId, ct).ConfigureAwait(false) is not null)
            {
                await source.TryStoreDerivation(sourceId, recipeFingerprint, output, recipeName, recipeVersion, ct)
                    .ConfigureAwait(false);
                return;
            }
        }

        if (_resolver.Registrations.Count > 0)
        {
            var fallback = _resolver.Registrations[0].Factory(_services);
            await fallback.TryStoreDerivation(sourceId, recipeFingerprint, output, recipeName, recipeVersion, ct)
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
