using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Koan.AI.Contracts;
using Koan.Core.Context;
using Koan.Core.Hosting.App;
using Koan.Core.Json;
using Koan.Core.Scope;

namespace Koan.AI.Caching;

internal readonly record struct AiCachePolicy(TimeSpan? Ttl);

internal static class AiCache
{
    private const int MaxInProcessEntries = 4096;
    private const int EvictionBatchSize = 1024;

    private static readonly ConcurrentDictionary<Type, AiCachePolicy?> PolicyCache = new();
    // One in-process store per answering pipeline (the host's, or a flow's Ai.With override): it lives and dies with
    // that pipeline, so a result never crosses hosts. A flow with no pipeline caches nothing.
    private static readonly ConditionalWeakTable<IAiPipeline, HostCacheStore> HostStores = new();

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

    internal static async Task<(bool Hit, T? Value)> TryGet<T>(string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var store = GetHostStore()?.Entries;
        if (store is not null && store.TryGetValue(key, out var entry))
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
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Fall back to in-process TTL cache if external ICacheClient is unavailable or rejects.
            }
        }

        return (false, default);
    }

    internal static async Task Set<T>(string key, T value, AiCachePolicy policy, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var now = DateTimeOffset.UtcNow;
        DateTimeOffset? expiresAt = policy.Ttl is { } ttl ? now.Add(ttl) : null;
        if (GetHostStore() is { } hostStore)
        {
            var store = hostStore.Entries;
            lock (hostStore.EvictionLock)
            {
                if (!store.ContainsKey(key) && store.Count >= MaxInProcessEntries)
                {
                    EvictOverflow(store, now);
                }

                store[key] = new CacheEntry(value, expiresAt, now, ++hostStore.NextSequence);
            }
        }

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
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Best-effort write-through to optional ICacheClient.
            }
        }
    }

    internal static int GetInProcessEntryCount() => GetHostStore()?.Entries.Count ?? 0;

    private static HostCacheStore? GetHostStore()
        => Ai.TryResolve() is { } pipeline ? HostStores.GetValue(pipeline, static _ => new HostCacheStore()) : null;

    private static void EvictOverflow(ConcurrentDictionary<string, CacheEntry> store, DateTimeOffset now)
    {
        PruneExpired(store, now);
        if (store.Count < MaxInProcessEntries)
        {
            return;
        }

        var targetRemaining = MaxInProcessEntries - EvictionBatchSize;
        var removeCount = store.Count - targetRemaining;
        if (removeCount <= 0)
        {
            return;
        }

        var oldestKeys = store
            .OrderBy(static kv => kv.Value.StoredAtUtc)
            .ThenBy(static kv => kv.Value.Sequence)
            .Take(removeCount)
            .Select(static kv => kv.Key)
            .ToArray();

        foreach (var oldKey in oldestKeys)
        {
            store.TryRemove(oldKey, out _);
        }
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

        var getAsyncMethod = readerType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .SingleOrDefault(static method => method is { Name: "Get", IsGenericMethodDefinition: true });
        var setAsyncMethod = writerType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .SingleOrDefault(static method => method is { Name: "Set", IsGenericMethodDefinition: true });
        var keyCtor = keyType.GetConstructor([typeof(string)]);
        var ttlProp = optionsType.GetProperty("AbsoluteTtl", BindingFlags.Public | BindingFlags.Instance);
        if (getAsyncMethod is null || setAsyncMethod is null || keyCtor is null || ttlProp is null)
        {
            return null;
        }

        // Reference-type-only closes over string (canonical System.__Canon code under NativeAOT), made once per process.
        return new CacheClientBridge(
            clientType,
            readerType,
            writerType,
            keyCtor,
            optionsType,
            ttlProp,
            getAsyncMethod.MakeGenericMethod(typeof(string)),
            setAsyncMethod.MakeGenericMethod(typeof(string)));
    }

    private sealed class HostCacheStore
    {
        public ConcurrentDictionary<string, CacheEntry> Entries { get; } = new(StringComparer.Ordinal);
        public object EvictionLock { get; } = new();
        public long NextSequence;
    }

    private sealed record CacheEntry(object? Value, DateTimeOffset? ExpiresAtUtc, DateTimeOffset StoredAtUtc, long Sequence);

    private sealed class CacheClientBridge
    {
        private readonly ConstructorInfo _keyCtor;
        private readonly Type _optionsType;
        private readonly PropertyInfo _ttlProp;
        private readonly MethodInfo _getTextMethod;
        private readonly MethodInfo _setTextMethod;
        private readonly Func<object, string, CancellationToken, ValueTask<string?>>? _compiledGet;
        private readonly Func<object, string, string, TimeSpan?, CancellationToken, ValueTask>? _compiledSet;

        public CacheClientBridge(
            Type clientType,
            Type readerType,
            Type writerType,
            ConstructorInfo keyCtor,
            Type optionsType,
            PropertyInfo ttlProp,
            MethodInfo getTextMethod,
            MethodInfo setTextMethod)
        {
            ClientType = clientType;
            _keyCtor = keyCtor;
            _optionsType = optionsType;
            _ttlProp = ttlProp;
            _getTextMethod = getTextMethod;
            _setTextMethod = setTextMethod;

            if (RuntimeFeature.IsDynamicCodeSupported)
            {
                _compiledGet = TryCompileGet(readerType, keyCtor, optionsType, getTextMethod);
                _compiledSet = TryCompileSet(writerType, keyCtor, optionsType, ttlProp, setTextMethod);
            }
        }

        public Type ClientType { get; }

        public async Task<string?> GetText(object client, string key, CancellationToken ct)
        {
            if (_compiledGet is not null)
            {
                return await _compiledGet(client, key, ct).ConfigureAwait(false);
            }

            var cacheKey = _keyCtor.Invoke([key]);
            var options = Activator.CreateInstance(_optionsType)!;
            var valueTaskObj = _getTextMethod.Invoke(client, [cacheKey, options, ct]);
            if (valueTaskObj is ValueTask<string?> vt)
            {
                return await vt.ConfigureAwait(false);
            }

            return null;
        }

        public async Task SetText(object client, string key, string json, TimeSpan? ttl, CancellationToken ct)
        {
            if (_compiledSet is not null)
            {
                await _compiledSet(client, key, json, ttl, ct).ConfigureAwait(false);
                return;
            }

            var cacheKey = _keyCtor.Invoke([key]);
            var options = Activator.CreateInstance(_optionsType)!;
            if (ttl is not null)
            {
                _ttlProp.SetValue(options, ttl);
            }

            var valueTaskObj = _setTextMethod.Invoke(client, [cacheKey, json, options, ct]);
            if (valueTaskObj is ValueTask vt)
            {
                await vt.ConfigureAwait(false);
            }
        }

        private static Func<object, string, CancellationToken, ValueTask<string?>>? TryCompileGet(
            Type readerType,
            ConstructorInfo keyCtor,
            Type optionsType,
            MethodInfo getTextMethod)
        {
            if (getTextMethod.ReturnType != typeof(ValueTask<string?>)
                || (!optionsType.IsValueType && optionsType.GetConstructor(Type.EmptyTypes) is null))
            {
                return null;
            }

            var parameters = getTextMethod.GetParameters();
            if (parameters.Length != 3
                || parameters[0].ParameterType != keyCtor.DeclaringType
                || parameters[1].ParameterType != optionsType
                || parameters[2].ParameterType != typeof(CancellationToken))
            {
                return null;
            }

            var clientParam = Expression.Parameter(typeof(object), "client");
            var keyParam = Expression.Parameter(typeof(string), "key");
            var ctParam = Expression.Parameter(typeof(CancellationToken), "ct");

            var call = Expression.Call(
                Expression.Convert(clientParam, readerType),
                getTextMethod,
                Expression.New(keyCtor, keyParam),
                Expression.New(optionsType),
                ctParam);

            return Expression.Lambda<Func<object, string, CancellationToken, ValueTask<string?>>>(
                call,
                clientParam,
                keyParam,
                ctParam).Compile();
        }

        private static Func<object, string, string, TimeSpan?, CancellationToken, ValueTask>? TryCompileSet(
            Type writerType,
            ConstructorInfo keyCtor,
            Type optionsType,
            PropertyInfo ttlProp,
            MethodInfo setTextMethod)
        {
            if (setTextMethod.ReturnType != typeof(ValueTask)
                || (!optionsType.IsValueType && optionsType.GetConstructor(Type.EmptyTypes) is null))
            {
                return null;
            }

            var parameters = setTextMethod.GetParameters();
            if (parameters.Length != 4
                || parameters[0].ParameterType != keyCtor.DeclaringType
                || parameters[1].ParameterType != typeof(string)
                || parameters[2].ParameterType != optionsType
                || parameters[3].ParameterType != typeof(CancellationToken))
            {
                return null;
            }

            var ttlSetMethod = ttlProp.GetSetMethod(nonPublic: false);
            if (ttlSetMethod is null)
            {
                return null;
            }

            Expression ttlValueExpr;
            var ttlParam = Expression.Parameter(typeof(TimeSpan?), "ttl");
            if (ttlProp.PropertyType == typeof(TimeSpan?))
            {
                ttlValueExpr = ttlParam;
            }
            else if (ttlProp.PropertyType == typeof(TimeSpan))
            {
                ttlValueExpr = Expression.Property(ttlParam, nameof(Nullable<TimeSpan>.Value));
            }
            else
            {
                return null;
            }

            var clientParam = Expression.Parameter(typeof(object), "client");
            var keyParam = Expression.Parameter(typeof(string), "key");
            var jsonParam = Expression.Parameter(typeof(string), "json");
            var ctParam = Expression.Parameter(typeof(CancellationToken), "ct");

            var optionsVar = Expression.Variable(optionsType, "options");
            var assignOptions = Expression.Assign(optionsVar, Expression.New(optionsType));
            var setTtl = Expression.IfThen(
                Expression.Property(ttlParam, nameof(Nullable<TimeSpan>.HasValue)),
                Expression.Call(optionsVar, ttlSetMethod, ttlValueExpr));
            var call = Expression.Call(
                Expression.Convert(clientParam, writerType),
                setTextMethod,
                Expression.New(keyCtor, keyParam),
                jsonParam,
                optionsVar,
                ctParam);

            var body = Expression.Block([optionsVar], assignOptions, setTtl, call);
            return Expression.Lambda<Func<object, string, string, TimeSpan?, CancellationToken, ValueTask>>(
                body,
                clientParam,
                keyParam,
                jsonParam,
                ttlParam,
                ctParam).Compile();
        }
    }
}
