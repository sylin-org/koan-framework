using Koan.Data.Abstractions.Failures;

namespace Koan.Data.Abstractions;

/// <summary>Key-erased Entity mutation result with a safe commit fact.</summary>
public record MutationResult<TEntity>(
    object Key,
    MutationOutcome Outcome,
    TEntity? Entity,
    DataCommitOutcome CommitOutcome);

/// <summary>Typed Entity mutation result with a safe commit fact.</summary>
public sealed record MutationResult<TEntity, TKey>(
    TKey TypedKey,
    MutationOutcome Outcome,
    TEntity? Entity,
    DataCommitOutcome CommitOutcome)
    : MutationResult<TEntity>(TypedKey!, Outcome, Entity, CommitOutcome)
    where TKey : notnull
{
    public new TKey Key => TypedKey;
}
