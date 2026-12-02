namespace Koan.Data.Abstractions.Instructions;

public interface IInstructionExecutor<TEntity> where TEntity : class
{
    Task<TResult> Execute<TResult>(Instruction instruction, CancellationToken ct = default);
}