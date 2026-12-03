using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Threading;

namespace Koan.Data.Axes.Integration.Tests;

[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class ShardedAttribute : Attribute;

internal static class ShardMetadata
{
    private static readonly ConcurrentDictionary<Type, bool> Cache = new();
    public static bool IsSharded(Type t)
        => Cache.GetOrAdd(t, static x => x.GetCustomAttribute<ShardedAttribute>(inherit: true) is not null);
}

/// <summary>The ambient shard scope — selects the data source a <c>[Sharded]</c> entity routes to (the tenant-scope analogue).</summary>
public static class ShardAmbient
{
    private static readonly AsyncLocal<string?> _shard = new();
    public static string? Current => _shard.Value;
    public static IDisposable Use(string? shard)
    {
        var prev = _shard.Value;
        _shard.Value = shard;
        return new Scope(prev);
    }
    private sealed class Scope(string? previous) : IDisposable
    {
        private bool _done;
        public void Dispose() { if (_done) return; _done = true; _shard.Value = previous; }
    }
}
