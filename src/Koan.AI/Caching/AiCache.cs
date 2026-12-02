using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Koan.Core.Context;
using Koan.Core.Hosting.App;
using Koan.Core.Json;
using Koan.Core.Scope;

namespace Koan.AI.Caching;

internal readonly record struct AiCachePolicy(TimeSpan? Ttl);

internal static class AiCache
{
    private static readonly ConcurrentDictionary<Type, AiCachePolicy?> PolicyCache = new();
    private static readonly ConditionalWeakTable<object, ConcurrentDictionary<string, CacheEntry>> HostStores = new();
    private static readonly object DefaultHostSentinel = new();

    private static readonly Lazy<CacheClientBridge?> Bridge = new(CreateBridge, LazyThreadSafetyMode.ExecutionAndPublication);

    internal static bool TryGetPolicy(Type targetType, out AiCachePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(targetType);
        var resolved = PolicyCache.GetOrAdd(targetType, ResolvePolicy);
        if (resolved is { } found)
        {
            policy = found;
            return true;
        }

        policy = default;
        return false;
    }

    internal static string BuildKey(
        Type targetType,
        string? modelOrSource,
        string input,
        string? instruction)
    {
        var scopeKey = ResolveScopeKey();
        var typeName = targetType.FullName ?? targetType.Name;
        var modelToken = string.IsNullOrWhiteSpace(modelOrSource) ? "default" : modelOrSource.Trim();
        var payload = $"{input}\0{instruction ?? string.Empty}";
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        var hash = Convert.ToHexStringLower(hashBytes);
        return $"ai:{scopeKey}:{typeName}:{modelToken}:{hash}";
    }

    internal static async Task<(bool Hit, T? Value)> TryGetAsync<T>(string key, CancellationToken ct)
    {
        var store = GetHostStore();
        if (store.TryGetValue(key, out var entry))
        {
            if (entry.ExpiresAtUtc is null || entry.ExpiresAtUtc.Value > DateTimeOffset.UtcNow)
            {
                if (entry.Value is T typed)
                {
                    return (true, typed);
                }
            }
            else
            {
                store.TryRemove(key, out _);
            }
        }

        var bridge = Bridge.Value;
        if (bridge is not null && ResolveCacheClient(bridge) is { } client)
        {
            try
            {
                // ARCH-0150: the external cache carries the AI result as its JSON text, so the reflective bridge is closed over
                // string alone (a reference type) and T, which [AiCache] admits as a struct, is never a reflective close.
                var json = await bridge.GetText(client, key, ct).ConfigureAwait(false);
                if (json is not null && JsonSerializer.Deserialize<T>(json, KoanJson.WireOptions) is { } val)
                {
                    return (true, val);
                }
            }
            catch
            {
                // Fall back to in-process TTL cache if external ICacheClient is unavailable or rejects.
            }
        }

        return (false, default);
    }

    internal static async Task SetAsync<T>(string key, T value, AiCachePolicy policy, CancellationToken ct)
    {
        DateTimeOffset? expiresAt = policy.Ttl is { } ttl ? DateTimeOffset.UtcNow.Add(ttl) : null;
        var store = GetHostStore();
        if (store.Count > 4096)
        {
            PruneExpired(store, DateTimeOffset.UtcNow);
        }

        store[key] = new CacheEntry(value, expiresAt);

        var bridge = Bridge.Value;
        if (bridge is not null && ResolveCacheClient(bridge) is { } client)
        {
            try
            {
                if (value is not null)
                {
                    var json = JsonSerializer.Serialize(value, KoanJson.WireOptions);
                    await bridge.SetText(client, key, json, policy.Ttl, ct).ConfigureAwait(false);
                }
            }
            catch
            {
                // Best-effort write-through to optional ICacheClient.
            }
        }
    }

    private static ConcurrentDictionary<string, CacheEntry> GetHostStore()
    {
        var hostKey = (object?)Ai.TryResolve() ?? (object?)AppHost.Current ?? DefaultHostSentinel;
        return HostStores.GetValue(hostKey, static _ => new ConcurrentDictionary<string, CacheEntry>(StringComparer.Ordinal));
    }

    private static void PruneExpired(ConcurrentDictionary<string, CacheEntry> store, DateTimeOffset now)
    {
        foreach (var pair in store)
        {
            if (pair.Value.ExpiresAtUtc is { } exp && exp <= now)
            {
                store.TryRemove(pair.Key, out _);
            }
        }
    }

    private static AiCachePolicy? ResolvePolicy(Type targetType)
    {
        if (targetType.GetCustomAttribute<AiCacheAttribute>(inherit: true) is { } aiCache)
        {
            return new AiCachePolicy(aiCache.Seconds > 0 ? TimeSpan.FromSeconds(aiCache.Seconds) : null);
        }

        foreach (var attr in targetType.GetCustomAttributes(inherit: true))
        {
            var attrType = attr.GetType();
            if (!string.Equals(attrType.Name, "CacheableAttribute", StringComparison.Ordinal))
            {
                continue;
            }

            if (attrType.GetProperty("AbsoluteTtl", BindingFlags.Public | BindingFlags.Instance) is { } ttlProp
                && ttlProp.GetValue(attr) is TimeSpan ttl)
            {
                return new AiCachePolicy(ttl > TimeSpan.Zero ? ttl : null);
            }

            if (attrType.GetProperty("TtlSeconds", BindingFlags.Public | BindingFlags.Instance) is { } secProp
                && secProp.GetValue(attr) is int sec)
            {
                return new AiCachePolicy(sec > 0 ? TimeSpan.FromSeconds(sec) : null);
            }

            return new AiCachePolicy(TimeSpan.FromSeconds(300));
        }

        return null;
    }

    private static string ResolveScopeKey()
    {
        var services = AppHost.Current;
        if (services is null)
        {
            return "host";
        }

        try
        {
            if (services.GetService(typeof(ScopePlan)) is ScopePlan plan && !plan.IsEmpty)
            {
                var parts = new List<string>(plan.Dimensions.Count);
                foreach (var dimension in plan.Dimensions)
                {
                    var value = dimension.Read();
                    parts.Add($"{dimension.Id}={value.Kind}:{value.Value ?? ""}");
                }

                if (parts.Count > 0)
                {
                    return string.Join(";", parts);
                }
            }

            if (services.GetService(typeof(KoanContextCarrierRegistry)) is KoanContextCarrierRegistry carriers)
            {
                var captured = carriers.Capture();
                if (captured is { Count: > 0 })
                {
                    return string.Join(";", captured.OrderBy(static kv => kv.Key, StringComparer.Ordinal)
                        .Select(static kv => $"{kv.Key}={kv.Value}"));
                }
            }
        }
        catch (ObjectDisposedException)
        {
            return "host";
        }

        return "host";
    }

    private static object? ResolveCacheClient(CacheClientBridge bridge)
    {
        var services = AppHost.Current;
        if (services is null) return null;
        try
        {
            return services.GetService(bridge.ClientType);
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    private static CacheClientBridge? CreateBridge()
    {
        var clientType = Type.GetType("Koan.Cache.Abstractions.Stores.ICacheClient, Koan.Cache.Abstractions", throwOnError: false);
        var readerType = Type.GetType("Koan.Cache.Abstractions.Stores.ICacheReader, Koan.Cache.Abstractions", throwOnError: false);
        var writerType = Type.GetType("Koan.Cache.Abstractions.Stores.ICacheWriter, Koan.Cache.Abstractions", throwOnError: false);
        var keyType = Type.GetType("Koan.Cache.Abstractions.Primitives.CacheKey, Koan.Cache.Abstractions", throwOnError: false);
        var optionsType = Type.GetType("Koan.Cache.Abstractions.Primitives.CacheEntryOptions, Koan.Cache.Abstractions", throwOnError: false);

        if (clientType is null || readerType is null || writerType is null || keyType is null || optionsType is null)
        {
            return null;
        }

        var getAsyncMethod = readerType.GetMethod("GetAsync", BindingFlags.Public | BindingFlags.Instance);
        var setAsyncMethod = writerType.GetMethod("SetAsync", BindingFlags.Public | BindingFlags.Instance);
        var keyCtor = keyType.GetConstructor([typeof(string)]);
        var ttlProp = optionsType.GetProperty("AbsoluteTtl", BindingFlags.Public | BindingFlags.Instance);
        if (getAsyncMethod is null || setAsyncMethod is null || keyCtor is null || ttlProp is null)
        {
            return null;
        }

        // Reference-type-only closes over string (canonical System.__Canon code under NativeAOT), made once per process.
        return new CacheClientBridge(
            clientType,
            keyCtor,
            optionsType,
            ttlProp,
            getAsyncMethod.MakeGenericMethod(typeof(string)),
            setAsyncMethod.MakeGenericMethod(typeof(string)));
    }

    private sealed record CacheEntry(object? Value, DateTimeOffset? ExpiresAtUtc);

    private sealed class CacheClientBridge(
        Type clientType,
        ConstructorInfo keyCtor,
        Type optionsType,
        PropertyInfo ttlProp,
        MethodInfo getTextMethod,
        MethodInfo setTextMethod)
    {
        public Type ClientType { get; } = clientType;

        public async Task<string?> GetText(object client, string key, CancellationToken ct)
        {
            var cacheKey = keyCtor.Invoke([key]);
            var options = Activator.CreateInstance(optionsType)!;
            var valueTaskObj = getTextMethod.Invoke(client, [cacheKey, options, ct]);
            if (valueTaskObj is ValueTask<string?> vt)
            {
                return await vt.ConfigureAwait(false);
            }

            return null;
        }

        public async Task SetText(object client, string key, string json, TimeSpan? ttl, CancellationToken ct)
        {
            var cacheKey = keyCtor.Invoke([key]);
            var options = Activator.CreateInstance(optionsType)!;
            if (ttl is not null)
            {
                ttlProp.SetValue(options, ttl);
            }

            var valueTaskObj = setTextMethod.Invoke(client, [cacheKey, json, options, ct]);
            if (valueTaskObj is ValueTask vt)
            {
                await vt.ConfigureAwait(false);
            }
        }
    }
}
