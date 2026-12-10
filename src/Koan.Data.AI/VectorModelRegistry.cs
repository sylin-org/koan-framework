using Koan.Core.Hosting.App;
using Koan.Core.Scope;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Data.AI;

/// <summary>
/// Durable, per-(entity, partition) record of which embedding model(s) have produced the vectors in
/// an index (AI-0036 P2 / W4 follow-up). It is the durable, O(1) backing the
/// <see cref="VectorModelGuard"/> hard throw needs: maintained incrementally as vectors are written
/// (one tiny record per entity+partition), so each guard reads it instead of scanning
/// <see cref="EmbeddingState{TEntity}"/>.
/// </summary>
/// <remarks>
/// Framework-managed, invisible to users. Partitioned like the vectors it describes (DATA-0077:
/// tenancy is a partition) — the registry record for partition P lives in P's store, keyed by P.
/// </remarks>
[FrameworkEntity]
internal sealed class VectorModelRegistry<TEntity> : Entity
    where TEntity : class
{
    /// <summary>The partition this registry describes ("" = default/no partition).</summary>
    public required string Partition { get; set; }

    /// <summary>The distinct embedding models that have produced vectors in this (entity, partition) index.</summary>
    public List<string> Models { get; set; } = new();

    /// <summary>ID: "vmr:{entityType}:{partition}" (plus active scope dimensions when scoped).</summary>
    public static string MakeId(string? partition)
    {
        var baseId = $"vmr:{EmbeddingScopeKey.Component(typeof(TEntity).FullName ?? typeof(TEntity).Name)}{EmbeddingScopeKey.Component(Koan.Core.Naming.PartitionName.Normalize(partition) ?? string.Empty)}";
        var scope = EmbeddingScopeKey.For<VectorModelRegistry<TEntity>>();
        return scope.Length == 0 ? baseId : $"{baseId}:{scope}";
    }
}

internal static class EmbeddingScopeKey
{
    /// <summary>
    /// One id component, length-prefixed so a value holding the id's own delimiters can never read as the
    /// boundary of its neighbour: distinct (type, value, scope) tuples always compose distinct ids.
    /// </summary>
    public static string Component(string value) => $"{value.Length}:{value}";

    public static string For<T>() where T : class
    {
        if (AppHost.Current?.GetService(typeof(ScopePlan)) is not ScopePlan plan || plan.IsEmpty)
        {
            return string.Empty;
        }

        var subject = plan.For(typeof(T));
        if (subject.IsEmpty)
        {
            return string.Empty;
        }

        List<string>? parts = null;
        foreach (var dimension in subject.Dimensions)
        {
            var current = dimension.Read();
            if (current.Kind == ScopeValueKind.Concrete && current.Value is { Length: > 0 } value)
            {
                parts ??= [];
                parts.Add($"{Component(dimension.Id)}{Component(value)}");
            }
        }

        return parts is { Count: > 0 } ? string.Join(";", parts) : string.Empty;
    }
}
