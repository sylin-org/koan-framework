using System;
using Koan.Core.Context;

namespace Koan.Storage.Keys;

/// <summary>
/// Carries a storage operation's semantic subject through the type-erased <see cref="ScopedStorageService"/>
/// boundary. The Storage identity compiler uses that type to apply the shared scope plan, including a
/// subject's <c>[HostScoped]</c> applicability. A raw <c>IStorageService</c> operation has no subject and isolates
/// by default. Infrastructure can deliberately declare an explicit host operation.
/// </summary>
public static class StorageScope
{
    internal static Type? CurrentType => KoanContext.Get<StorageScopeState>()?.EntityType;
    internal static bool IsHostScope => KoanContext.Get<StorageScopeState>()?.HostScope ?? false;

    /// <summary>Enter a typed storage scope for the lifetime of the op (the type-aware layers set this).</summary>
    public static IDisposable For(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return KoanContext.Push(new StorageScopeState(entityType, false));
    }

    /// <summary>Enter an explicit control-plane scope whose physical storage key is not scoped.</summary>
    public static IDisposable HostScoped() => KoanContext.Push(new StorageScopeState(null, true));

    private sealed record StorageScopeState(Type? EntityType, bool HostScope);
}
