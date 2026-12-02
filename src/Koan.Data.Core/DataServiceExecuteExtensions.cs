using Koan.Data.Abstractions.Instructions;

namespace Koan.Data.Core;

/// <summary>
/// Helper to execute typed instructions against a repository when the key type is not known at compile time.
/// </summary>
public static class DataServiceExecuteExtensions
{
    /// <summary>
    /// Execute an instruction for the specified aggregate, resolving its key type from metadata.
    /// </summary>
    public static async Task<TResult> Execute<TEntity, TResult>(this IDataService data, Instruction instruction, CancellationToken ct = default) where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(instruction);
        if (data is DataService core)
            core.DemandForEntity<TEntity>(instruction.EffectiveEffect(), "entity instruction");

        // The Entity's generated operations resolve GetRepository<TEntity, TKey>() under its own key type, so no generic
        // method is closed over the key at run time (ARCH-0150).
        _ = AggregateMetadata.GetIdSpec(typeof(TEntity)) ?? throw new InvalidOperationException($"No Identifier on {typeof(TEntity).Name}");
        var repo = Model.EntityShape.For(typeof(TEntity)).GetRepositoryUntyped(data);
        if (repo is IInstructionExecutor<TEntity> exec)
        {
            return await exec.ExecuteAsync<TResult>(instruction, ct);
        }
        throw new NotSupportedException($"Repository for {typeof(TEntity).Name} does not support instruction '{instruction.Name}'.");
    }

    /// <summary>
    /// Execute an instruction when the key type is already known, avoiding reflection.
    /// </summary>
    public static async Task<TResult> Execute<TEntity, TKey, TResult>(this IDataService data, Instruction instruction, CancellationToken ct = default)
        where TEntity : class, Abstractions.IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(instruction);
        if (data is DataService core)
            core.DemandForEntity<TEntity>(instruction.EffectiveEffect(), "entity instruction");

        var repo = data.GetRepository<TEntity, TKey>();
        if (repo is IInstructionExecutor<TEntity> exec)
        {
            return await exec.ExecuteAsync<TResult>(instruction, ct);
        }
        throw new NotSupportedException($"Repository for {typeof(TEntity).Name} does not support instruction '{instruction.Name}'.");
    }
}
