using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Relationships;
using Koan.Data.Core.Sorting;
using Koan.Data.Core.Transfers;

namespace Koan.Data.Core.Model;

/// <summary>Common non-generic base for all Koan entities.</summary>
public abstract partial class EntityBase : IEntity
{
    // Relationship metadata is the active host's singleton, resolved on every invocation so a closed Entity type never
    // retains a service from an earlier, disposed host.
    public IRelationshipMetadata GetRelationshipService()
        => ResolveRelationshipService();

    internal static IRelationshipMetadata ResolveRelationshipService()
    {
        var services = Koan.Core.Hosting.App.AppHost.Current;
        // Child edges are the host catalog's (data 2): without a host there is none to read.
        if (services is null)
            throw new InvalidOperationException(
                "Relationship navigation reads the host's Entity catalog. Compose the host with builder.Services.AddKoan() first.");

        return services.GetService(typeof(IRelationshipMetadata)) as IRelationshipMetadata
            ?? throw new InvalidOperationException(
                "Relationship navigation reads the host's Entity catalog, and this host does not compose Koan Data. " +
                "Reference Koan.Data.Core and compose the host with builder.Services.AddKoan().");
    }
}

/// <summary>Keyed Koan Entity base with explicit identifier type.</summary>
public abstract partial class Entity<TKey> : EntityBase, IEntity<TKey>
    where TKey : notnull
{
    [Key]
    public virtual TKey Id { get; set; } = default!;
}

/// <summary>Default string-keyed Koan Entity base with automatic GUID v7 generation.</summary>
public abstract partial class Entity : Entity<string>
{
    private string? _id;

    /// <summary>
    /// Gets or sets the entity ID. Automatically generates a GUID v7 value on first access if not already set.
    /// This promotes auto-safe ID patterns while allowing explicit override when needed.
    /// </summary>
    public override string Id
    {
        get => _id ??= Guid.CreateVersion7().ToString();
        set => _id = value;
    }
}

/// <summary>
/// Awaitable count accessor with fluent API.
/// Simple: <c>await Todo.Count</c> (defaults to optimized)
/// Explicit: <c>await Todo.Count.Exact(ct)</c>, <c>await Todo.Count.Fast(ct)</c>
/// </summary>
public readonly struct EntityCountAccessor<TEntity>
    where TEntity : class, IEntity
{
    public TaskAwaiter<long> GetAwaiter()
        => EntityOperations<TEntity>.Current.Count(CountStrategy.Optimized, default).GetAwaiter();

    public Task<long> Exact(CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.Count(CountStrategy.Exact, ct);

    public Task<long> Fast(CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.Count(CountStrategy.Fast, ct);

    public Task<long> Optimized(CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.Count(CountStrategy.Optimized, ct);

    public Task<long> Where(Expression<Func<TEntity, bool>> predicate, CountStrategy strategy = CountStrategy.Optimized, CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.Count(predicate, strategy, ct);

    public Task<long> Query(QueryDefinition query, CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.Count(query, ct);

    public Task<long> Partition(string partition, CountStrategy strategy = CountStrategy.Exact, CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.Count(partition, strategy, ct);
}
