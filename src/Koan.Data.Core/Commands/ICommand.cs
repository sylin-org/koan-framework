namespace Koan.Data.Core.Commands;

/// <summary>
/// One write, as a value (DATA-0167). <c>await new Reply(...).Send(ct)</c> runs it in a hold of its own, in this flow, and answers
/// with its outcome. It reads and writes through the ordinary Entity verbs, sees its own writes, and commits whole on
/// <see cref="Outcome{TResult}.Done"/> or leaves nothing. It carries every id it creates, and does no slow work, because every
/// other writer of the store waits while it runs.
/// </summary>
public interface ICommand<TResult>
{
    /// <summary>
    /// <paramref name="ct"/> is the sender's. Any throw but a <see cref="Refusal"/> becomes
    /// <see cref="Outcome{TResult}.Failed"/>. <c>EntityContext.Commit</c> and <c>Rollback</c> refuse here, since returning is what ends the hold.
    /// </summary>
    Task<Outcome<TResult>> Run(CancellationToken ct);
}

/// <summary>
/// Marks an <see cref="ICommand{TResult}"/> as portable across routes that do not declare
/// <c>write.heldTransaction</c>: when the ambient route cannot hold a native transaction, sending falls back to a
/// deferred <see cref="Transactions.TransactionGuarantee.Coordinated"/> transaction scope.
/// </summary>
public interface IPortableCommand<TResult> : ICommand<TResult>;

/// <summary>
/// Marks a command class as portable across routes that do not declare <c>write.heldTransaction</c>, falling back
/// to a deferred <see cref="Transactions.TransactionGuarantee.Coordinated"/> transaction scope.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class PortableCommandAttribute : Attribute;
