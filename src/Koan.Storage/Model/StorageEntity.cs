using System.Text;
using System.Text.Json;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Storage;
using Koan.Storage.Abstractions;
using Koan.Storage.Extensions;
using Koan.Storage.Keys;
using Koan.Storage.Model;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Storage.Model
{
    /// <summary>Base class for storage-backed entities with static creation and key-access extensions.</summary>
    public abstract class StorageEntity : Entity, IStorageObject
{
    // IStorageObject properties (minimal baseline, derived types may add more fields). Key, Provider and Container name
    // the stored object removal deletes, so they are server-owned on the wire (SEC-0044).
    [ServerOwned]
    public string Key { get; set; } = "";
    public string? Name { get; set; }
    public string? ContentType { get; set; }
    public long Size { get; set; }
    public string? ContentHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    [ServerOwned]
    public string? Provider { get; set; }
    [ServerOwned]
    public string? Container { get; set; }
    public IReadOnlyDictionary<string, string>? Tags { get; set; }

    // Resolve target profile/container from attribute or options default
    internal static (string Profile, string Container) ResolveBinding(Type entityType, string? overrideContainer = null)
    {
        var attr = entityType.GetCustomAttributes(typeof(StorageBindingAttribute), inherit: false).OfType<StorageBindingAttribute>().FirstOrDefault();
        var profile = attr?.Profile ?? "";
        var container = overrideContainer ?? attr?.Container ?? "";
        return (profile, container);
    }

    internal static IStorageService Storage()
        => (Koan.Core.Hosting.App.AppHost.Current?.GetService(typeof(IStorageService)) as IStorageService)
           ?? throw new InvalidOperationException("IStorageService not available. Ensure AppBootstrapper.InitializeModules() ran and AppHost.Current is set (greenfield boot).");

    // Carry the entity type through the type-erased storage boundary so Storage can compile the applicable
    // segmentation dimensions once and honor [HostScoped] subjects.
    private IDisposable Scope() => StorageScope.For(GetType());

    // Instance operations
    public async Task<string> ReadAllText(Encoding? encoding = null, CancellationToken ct = default)
    {
        using var _scope = Scope();
        var (profile, container) = InstanceBinding();
        return await Storage().ReadAllText(profile, container, Key, encoding, ct);
    }

    public async Task<byte[]> ReadAllBytes(CancellationToken ct = default)
    {
        using var _scope = Scope();
        var (profile, container) = InstanceBinding();
        return await Storage().ReadAllBytes(profile, container, Key, ct);
    }

    public async Task<string> ReadRangeAsString(long from, long to, Encoding? encoding = null, CancellationToken ct = default)
    {
        using var _scope = Scope();
        var (profile, container) = InstanceBinding();
        return await Storage().ReadRangeAsString(profile, container, Key, from, to, encoding, ct);
    }

    // Stream-based reads (DX helpers)
    public async Task<Stream> OpenRead(CancellationToken ct = default)
    {
        using var _scope = Scope();
        var (profile, container) = InstanceBinding();
        return await Storage().Read(profile, container, Key, ct);
    }

    public async Task<(Stream Stream, long? Length)> OpenReadRange(long? from = null, long? to = null, CancellationToken ct = default)
    {
        using var _scope = Scope();
        var (profile, container) = InstanceBinding();
        return await Storage().ReadRange(profile, container, Key, from, to, ct);
    }

    public async Task<ObjectStat?> Head(CancellationToken ct = default)
    {
        using var _scope = Scope();
        var (profile, container) = InstanceBinding();
        return await Storage().Head(profile, container, Key, ct);
    }

    public async Task<bool> Delete(CancellationToken ct = default)
    {
        using var _scope = Scope();
        var (profile, container) = InstanceBinding();
        return await Storage().Delete(profile, container, Key, ct);
    }

    public async Task<TTarget> CopyTo<TTarget>(CancellationToken ct = default)
        where TTarget : class, IStorageObject
    {
        // STOR-0011: a tiering copy composes with the SOURCE type's axes (same-tenant tiering is the supported case;
        // a cross-type transfer whose target carries different axes is an accepted limitation — the guard fires for
        // the source type, and the single TransferToProfile key cannot express a re-scoped target).
        using var _scope = Scope();
        // If this is a lightweight proxy (no provider known), defer to default profile resolution
        var (sourceProfile, sourceContainer) = string.IsNullOrWhiteSpace(Provider)
            ? ("", "")
            : InstanceBinding();
        var (targetProfile, targetContainer) = ResolveBinding(typeof(TTarget));
        var obj = await Storage().TransferToProfile(sourceProfile, sourceContainer, Key, targetProfile, targetContainer, deleteSource: false, ct);
        return To<TTarget>(obj, Key);
    }

    public async Task<TTarget> MoveTo<TTarget>(CancellationToken ct = default)
        where TTarget : class, IStorageObject
    {
        using var _scope = Scope();
        var (sourceProfile, sourceContainer) = string.IsNullOrWhiteSpace(Provider)
            ? ("", "")
            : InstanceBinding();
        var (targetProfile, targetContainer) = ResolveBinding(typeof(TTarget));
        var obj = await Storage().TransferToProfile(sourceProfile, sourceContainer, Key, targetProfile, targetContainer, deleteSource: true, ct);
        return To<TTarget>(obj, Key);
    }

    private (string Profile, string Container) InstanceBinding()
    {
        // Prefer the type-level binding; allow instance Container override when set
        var overrideContainer = string.IsNullOrWhiteSpace(Container) ? null : Container;
        return ResolveBinding(GetType(), overrideContainer);
    }

    // Map from StorageObject to TTarget (shallow copy of storage metadata).
    // STOR-0011 §5: the entity holds the LOGICAL key (the caller's name). The service-returned StorageObject.Key is
    // PHYSICAL (axis-composed); never derive .Key from it on the write-return path — pass the logical key explicitly.
    internal static TTarget Hydrate<TTarget>(StorageObject obj, string? logicalKey = null)
        where TTarget : class, IStorageObject
        => To<TTarget>(obj, logicalKey);

    internal static async Task<TEntity> OnboardCore<TEntity>(string name, Stream content, string? contentType = null, CancellationToken ct = default)
        where TEntity : StorageEntity, new()
    {
        using var _scope = StorageScope.For(typeof(TEntity));
        var (profile, container) = ResolveBinding(typeof(TEntity));
        var obj = await Storage().Onboard(name, content, contentType, profile, container, ct);
        return Hydrate<TEntity>(obj, name);
    }

    internal static TEntity RefCore<TEntity>(string key, string? name = null)
        where TEntity : StorageEntity, new()
    {
        var inst = new TEntity
        {
            Key = key,
            Name = name
        };
        var (_, container) = ResolveBinding(typeof(TEntity));
        inst.Container = container;
        return inst;
    }

    internal static Task<Stream> OpenReadCore<TEntity>(string key, CancellationToken ct = default)
        where TEntity : StorageEntity
    {
        using var _scope = StorageScope.For(typeof(TEntity));
        var (profile, container) = ResolveBinding(typeof(TEntity));
        return Storage().Read(profile, container, key, ct);
    }

    internal static Task<(Stream Stream, long? Length)> OpenReadRangeCore<TEntity>(string key, long? from = null, long? to = null, CancellationToken ct = default)
        where TEntity : StorageEntity
    {
        using var _scope = StorageScope.For(typeof(TEntity));
        var (profile, container) = ResolveBinding(typeof(TEntity));
        return Storage().ReadRange(profile, container, key, from, to, ct);
    }

    internal static async Task<ObjectStat?> HeadCore<TEntity>(string key, CancellationToken ct = default)
        where TEntity : StorageEntity
    {
        if (string.IsNullOrWhiteSpace(key)) return null;

        using var _scope = StorageScope.For(typeof(TEntity));
        var (profile, container) = ResolveBinding(typeof(TEntity));
        var stat = await Storage().Head(profile, container, key, ct);
        if (stat is null) return null;

        if (string.IsNullOrWhiteSpace(stat.ContentType))
        {
            var entity = (await Data<TEntity, string>.Query(e => ((IStorageObject)e).Key == key, ct)).FirstOrDefault();
            if (entity is IStorageObject so && !string.IsNullOrWhiteSpace(so.ContentType))
            {
                stat = stat with { ContentType = so.ContentType };
            }
        }
        return stat;
    }

    private static TTarget To<TTarget>(StorageObject obj, string? logicalKey = null)
        where TTarget : class, IStorageObject
    {
        var inst = Activator.CreateInstance<TTarget>();
        if (inst is StorageEntity se)
        {
            // Do NOT copy obj.Id - preserve entity's auto-generated GUID v7
            // The storage key is in obj.Key, not obj.Id
            se.Key = logicalKey ?? obj.Key;
            // STOR-0011 §5: StorageService sets StorageObject.Name = the (now physical, axis-composed) key; the
            // entity's Name must hold the LOGICAL name, not "acme/photo.jpg". Fall back to obj.Name only off-path.
            se.Name = logicalKey ?? obj.Name;
            se.ContentType = obj.ContentType;
            se.Size = obj.Size;
            se.ContentHash = obj.ContentHash;
            se.CreatedAt = obj.CreatedAt;
            se.UpdatedAt = obj.UpdatedAt;
            se.Provider = obj.Provider;
            se.Container = obj.Container;
            se.Tags = obj.Tags;
        }
        return inst;
    }
}
}

namespace Koan.Data.Core.Model
{
    /// <summary>C# 14 static storage operations for every <see cref="StorageEntity"/> subtype.</summary>
    public static class StorageEntityExtensions
    {
        extension<TEntity>(TEntity) where TEntity : StorageEntity, new()
        {
            public static async Task<TEntity> CreateTextFile(string name, string content, string? contentType = "text/plain; charset=utf-8", CancellationToken ct = default)
            {
                using var _scope = StorageScope.For(typeof(TEntity));
                var (profile, container) = StorageEntity.ResolveBinding(typeof(TEntity));
                var obj = await StorageEntity.Storage().CreateTextFile(name, content, contentType, profile, container, ct);
                return StorageEntity.Hydrate<TEntity>(obj, name);
            }

            public static async Task<TEntity> Create<TDoc>(string name, TDoc value, JsonSerializerOptions? options = null, string contentType = "application/json; charset=utf-8", CancellationToken ct = default)
            {
                using var _scope = StorageScope.For(typeof(TEntity));
                var (profile, container) = StorageEntity.ResolveBinding(typeof(TEntity));
                var obj = await StorageEntity.Storage().CreateJson(name, value, options, profile, container, contentType, ct);
                return StorageEntity.Hydrate<TEntity>(obj, name);
            }

            public static async Task<TEntity> Create(string name, ReadOnlyMemory<byte> bytes, string? contentType = "application/octet-stream", CancellationToken ct = default)
            {
                using var _scope = StorageScope.For(typeof(TEntity));
                var (profile, container) = StorageEntity.ResolveBinding(typeof(TEntity));
                var obj = await StorageEntity.Storage().Create(name, bytes, contentType, profile, container, ct);
                return StorageEntity.Hydrate<TEntity>(obj, name);
            }

            // Convenience overload to ensure byte[] goes to binary path (not JSON generic)
            public static async Task<TEntity> Create(string name, byte[] bytes, string? contentType = "application/octet-stream", CancellationToken ct = default)
            {
                using var _scope = StorageScope.For(typeof(TEntity));
                var (profile, container) = StorageEntity.ResolveBinding(typeof(TEntity));
                var obj = await StorageEntity.Storage().Create(name, (ReadOnlyMemory<byte>)bytes, contentType, profile, container, ct);
                return StorageEntity.Hydrate<TEntity>(obj, name);
            }

            public static Task<TEntity> Onboard(string name, Stream content, string? contentType = null, CancellationToken ct = default)
                => StorageEntity.OnboardCore<TEntity>(name, content, contentType, ct);

            // Static key-first helpers (DX): operate by key using type-level binding
            public static Task<Stream> OpenRead(string key, CancellationToken ct = default)
                => StorageEntity.OpenReadCore<TEntity>(key, ct);

            public static Task<(Stream Stream, long? Length)> OpenReadRange(string key, long? from = null, long? to = null, CancellationToken ct = default)
                => StorageEntity.OpenReadRangeCore<TEntity>(key, from, to, ct);

            public static Task<ObjectStat?> Head(string key, CancellationToken ct = default)
                => StorageEntity.HeadCore<TEntity>(key, ct);

            /// <summary>Lightweight key-addressed storage reference: <c>Model.Ref(key).ReadAllText()</c>.</summary>
            public static TEntity Ref(string key, string? name = null)
                => StorageEntity.RefCore<TEntity>(key, name);
        }
    }
}
