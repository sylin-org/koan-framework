using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>Executes provider-native instructions against an explicit container.</summary>
public interface IStoreInstructionExecutor<TEntity> where TEntity : class
{
    Task<TResult> Execute<TResult>(Instruction instruction, ContainerName container, CancellationToken ct = default);
}
