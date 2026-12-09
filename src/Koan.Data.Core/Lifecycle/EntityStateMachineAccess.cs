using System.Security.Claims;
using Koan.Data.Core.Commands;

namespace Koan.Data.Core.Lifecycle;

/// <summary>
/// The host's access decision for entity state-machine transitions run with a caller principal. Wired by the web layer
/// at startup without coupling <c>Koan.Data.Core</c> to authorization stacks; the decision it gives is the one every
/// other surface of the host gives for the same transition, user and row.
/// </summary>
public interface IEntityTransitionAccessEvaluator
{
    /// <summary>Refuses a malformed <paramref name="accessExpression"/> declared on <paramref name="verb"/> while the host starts.</summary>
    void ValidateDeclaration(Type entityType, string verb, string accessExpression);

    /// <summary>
    /// Decides whether <paramref name="user"/> may run <paramref name="transition"/> on <paramref name="entity"/>, the row
    /// the transition reads. <c>null</c> admits it; otherwise the reason the transition is refused.
    /// </summary>
    ValueTask<Reason?> Decide<TEntity>(TEntity entity, EntityTransitionInfo transition, ClaimsPrincipal user, CancellationToken ct)
        where TEntity : class;
}
