using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Core.Axes;
using Koan.Data.Core.Lexical;
using Koan.Data.Core.Relationships;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Core.Model;

/// <summary>
/// The key-erased half of an Entity's generated operations (ARCH-0150). Every Data.Core site that knows an Entity only as a
/// <see cref="Type"/> reaches its <c>(TEntity, TKey)</c> surface through this contract on <see cref="EntityOperations.KeyErased"/>:
/// the one static generic root is <see cref="EntityOperations{TEntity, TKey}"/>, created by the registry source generator, so
/// no generic method or type is closed over a key type at run time and NativeAOT has the native code for a value-type key.
/// </summary>
internal interface IEntityKeyErasedOperations
{
    /// <summary>The routed <c>IDataRepository&lt;TEntity, TKey&gt;</c>, boxed.</summary>
    object GetRepository(IDataService data);

    /// <summary>The facade's read-scope diagnostic for the Entity on its active route.</summary>
    IAxisScopeDiagnostics GetScopeDiagnostics(IDataService data);

    /// <summary>Whether the routed repository keeps a native full-text index, and its status.</summary>
    Task<LexicalProbeResult> ProbeLexical(IServiceProvider services, CancellationToken ct);

    /// <summary>Whether any row of this (child) Entity matches the parent foreign-key filter (the Restrict check).</summary>
    Task<bool> HasAnyByParentIds(Filter foreignKeyFilter, CancellationToken ct);

    /// <summary>
    /// Deletes, in bounded pages, the rows of this (child) Entity matching the parent foreign-key filter that
    /// <paramref name="admit"/> admits by boxed identifier (the Cascade edge; the caller's cycle guard).
    /// </summary>
    Task CascadeByParentIds(Filter foreignKeyFilter, Func<object, bool> admit, CancellationToken ct);

    /// <summary>
    /// Clears the foreign key of, and re-saves in bounded pages, the rows of this (child) Entity matching the parent
    /// foreign-key filter (the SetNull edge).
    /// </summary>
    Task SetNullByParentIds(Filter foreignKeyFilter, Action<object, object?> setForeignKey, CancellationToken ct);

    /// <summary>
    /// Loads this (child) Entity's rows for each parent identifier through <paramref name="executor"/>. The parent's
    /// <c>(TParent, TParentKey)</c> are the caller's static type arguments; the child's are this operations object's own.
    /// </summary>
    Task<IReadOnlyDictionary<TParentKey, IReadOnlyList<object>>> LoadByParentIds<TParent, TParentKey>(
        IRelationshipQueryExecutor executor,
        IReadOnlyCollection<TParentKey> parentIds,
        string referenceProperty,
        RelationshipQueryPolicy policy,
        CancellationToken ct)
        where TParent : class, IEntity<TParentKey>
        where TParentKey : notnull;

    /// <summary>Calls <paramref name="visitor"/> with this Entity's <c>(TEntity, TKey)</c>.</summary>
    TResult Accept<TResult>(IEntityKeyVisitor<TResult> visitor);
}

/// <summary>
/// Builds the view repository of a variant from its Entity root's generated operations. The caller already holds the
/// shared key type statically (<c>GetRepository&lt;TVariant, TKey&gt;</c>), and the root's operations supply the root type,
/// so the three-way <c>EntityVariantRepository&lt;TRoot, TVariant, TKey&gt;</c> closes without reflection (ARCH-0150).
/// </summary>
internal interface IEntityVariantRepositoryFactory<TKey>
    where TKey : notnull
{
    IDataRepository<TVariant, TKey> CreateVariantRepository<TVariant>(IDataService data)
        where TVariant : class, IEntity<TKey>;
}

internal sealed partial class EntityOperations<TEntity, TKey> : IEntityKeyErasedOperations, IEntityVariantRepositoryFactory<TKey>
{
    public object GetRepository(IDataService data)
        => data.GetRepository<TEntity, TKey>();

    public IAxisScopeDiagnostics GetScopeDiagnostics(IDataService data)
        => data.GetScopeDiagnostics<TEntity, TKey>();

    public async Task<LexicalProbeResult> ProbeLexical(IServiceProvider services, CancellationToken ct)
    {
        var repository = services.GetRequiredService<IDataService>().GetRepository<TEntity, TKey>();
        if (!DataCaps.Describe(repository, repository.GetType().Name).Has(DataCaps.Query.Lexical) ||
            repository is not ILexicalSearchRepository<TEntity, TKey> lexical)
        {
            return new LexicalProbeResult(KeepsNativeIndex: false, Status: null);
        }

        try
        {
            var status = await lexical.Status(ct).ConfigureAwait(false);
            return new LexicalProbeResult(KeepsNativeIndex: true, Status: status);
        }
        catch (NotSupportedException)
        {
            return new LexicalProbeResult(KeepsNativeIndex: false, Status: null);
        }
    }

    public async Task<bool> HasAnyByParentIds(Filter foreignKeyFilter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(foreignKeyFilter);
        var hit = await Data<TEntity, TKey>.First(QueryDefinition.All.Where(foreignKeyFilter), ct).ConfigureAwait(false);
        return hit is not null;
    }

    public async Task CascadeByParentIds(Filter foreignKeyFilter, Func<object, bool> admit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(foreignKeyFilter);
        ArgumentNullException.ThrowIfNull(admit);
        var batchSize = Infrastructure.Constants.Defaults.UnboundedLoopPageSize;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var query = QueryDefinition.All
                .Where(foreignKeyFilter)
                .WithPagination(1, batchSize)
                .WithCountStrategy(null);
            var rows = await Data<TEntity, TKey>.All(query, ct).ConfigureAwait(false);
            if (rows.Count == 0) break;

            var toDelete = new List<TKey>(rows.Count);
            foreach (var row in rows)
            {
                if (admit(row.Id))
                    toDelete.Add(row.Id);
            }

            if (toDelete.Count == 0) break;
            await Data<TEntity, TKey>.DeleteMany(toDelete, ct).ConfigureAwait(false);
            if (rows.Count < batchSize) break;
        }
    }

    public async Task SetNullByParentIds(Filter foreignKeyFilter, Action<object, object?> setForeignKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(foreignKeyFilter);
        ArgumentNullException.ThrowIfNull(setForeignKey);
        var batchSize = Infrastructure.Constants.Defaults.UnboundedLoopPageSize;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var query = QueryDefinition.All
                .Where(foreignKeyFilter)
                .WithPagination(1, batchSize)
                .WithCountStrategy(null);
            var rows = await Data<TEntity, TKey>.All(query, ct).ConfigureAwait(false);
            if (rows.Count == 0) break;

            foreach (var row in rows)
                setForeignKey(row, null);

            await Data<TEntity, TKey>.UpsertMany(rows, ct).ConfigureAwait(false);
            if (rows.Count < batchSize) break;
        }
    }

    public async Task<IReadOnlyDictionary<TParentKey, IReadOnlyList<object>>> LoadByParentIds<TParent, TParentKey>(
        IRelationshipQueryExecutor executor,
        IReadOnlyCollection<TParentKey> parentIds,
        string referenceProperty,
        RelationshipQueryPolicy policy,
        CancellationToken ct)
        where TParent : class, IEntity<TParentKey>
        where TParentKey : notnull
    {
        ArgumentNullException.ThrowIfNull(executor);
        var result = await executor.LoadChildren<TParent, TParentKey, TEntity, TKey>(
            parentIds,
            referenceProperty,
            policy: policy,
            ct: ct).ConfigureAwait(false);
        return result.ByParent.ToDictionary(
            static pair => pair.Key,
            static pair => (IReadOnlyList<object>)pair.Value.Cast<object>().ToArray());
    }

    public override TResult Accept<TResult>(IEntityKeyVisitor<TResult> visitor)
        => visitor.Visit<TEntity, TKey>();

    public IDataRepository<TVariant, TKey> CreateVariantRepository<TVariant>(IDataService data)
        where TVariant : class, IEntity<TKey>
        => new Polymorphism.EntityVariantRepository<TEntity, TVariant, TKey>(() => data.GetRepository<TEntity, TKey>());
}
