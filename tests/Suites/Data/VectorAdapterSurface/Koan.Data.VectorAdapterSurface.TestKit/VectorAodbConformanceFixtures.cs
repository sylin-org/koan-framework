using System;
using System.Collections.Concurrent;
using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Core;
using Koan.Core.Scope;
using Koan.Core.Semantics.Contributions;
using Koan.Data.Core.Model;
using Koan.Tenancy;

namespace Koan.Data.VectorAdapterSurface.TestKit;

// The shared, discoverable conformance fixtures for VectorConformance<TFactory> (ARCH-0103 §6, ARCH-0151). They mirror the
// record-plane conformance shard dimension/Doc set in the AdapterSurface TestKit, but for the vector plane. The entities carry
// NO [VectorAdapter] — they route to whichever vector adapter the conformance host elects — so the ONE kit works against
// any single-adapter host (InMemory Docker-free today; an HTTP adapter could adopt it). These types live in the vector
// TestKit, referenced ONLY by the vector adapter test projects, so data-core/tenancy never discover the shard dimension
// (off-proofs stay byte-identical), and the dimension is inert without an ambient shard.

/// <summary>Tenant-scoped conformance entity (Shared / RowScoped) — non-[HostScoped], so tenancy applies.</summary>
public sealed class VectorConformanceTenantDoc : Entity { }

/// <summary>Partition-isolated conformance entity (Container / ContainerScoped) — [HostScoped], tenancy-exempt.</summary>
[HostScoped]
public sealed class VectorConformancePartitionDoc : Entity { }

/// <summary>Source-routed conformance entity (Database / DatabaseScoped) — [HostScoped], only the shard axis applies.</summary>
[VectorConformanceSharded]
[HostScoped]
public sealed class VectorConformanceShardedDoc : Entity { }

/// <summary>Cosine similarity mandate entity — [HostScoped], tenancy-exempt.</summary>
[HostScoped]
public sealed class VectorSimilarityCosineDoc : Entity { }

/// <summary>Euclidean similarity mandate entity — [HostScoped], tenancy-exempt.</summary>
[HostScoped]
public sealed class VectorSimilarityEuclideanDoc : Entity { }

/// <summary>DotProduct similarity mandate entity — [HostScoped], tenancy-exempt.</summary>
[HostScoped]
public sealed class VectorSimilarityDotProductDoc : Entity { }

/// <summary>Managed-field logical isolation mandate entity — [HostScoped], tenancy-exempt.</summary>
[HostScoped]
public sealed class VectorManagedFieldDoc : Entity { }

/// <summary>ReadOnly source policy entity — [HostScoped], tenancy-exempt.</summary>
[HostScoped]
public sealed class VectorConformanceReadOnlyDoc : Entity { }

/// <summary>External source policy entity — [HostScoped], tenancy-exempt.</summary>
[HostScoped]
public sealed class VectorConformanceExternalDoc : Entity { }

[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class VectorConformanceShardedAttribute : Attribute;

internal static class VectorConformanceShardMetadata
{
    private static readonly ConcurrentDictionary<Type, bool> Cache = new();
    public static bool IsSharded(Type t)
        => Cache.GetOrAdd(t, static x => x.GetCustomAttribute<VectorConformanceShardedAttribute>(inherit: true) is not null);
}

/// <summary>Ambient shard selector for the Database conformance cell.</summary>
public static class VectorConformanceShardAmbient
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

/// <summary>The Physical scope dimension that folds the ambient shard into the routed source (and thence the vector
/// name); inert without an ambient shard.</summary>
public sealed class VectorConformanceShardModule : KoanModule, IContributeTo<ScopeContributionTarget>
{
    public void Contribute(ScopeContributionTarget target)
        => target.Optional(
            "vector-conformance-shard",
            static () => VectorConformanceShardAmbient.Current is { Length: > 0 } shard ? ScopeValue.For(shard) : ScopeValue.Missing,
            VectorConformanceShardMetadata.IsSharded,
            IsolationGrade.Physical);
}
