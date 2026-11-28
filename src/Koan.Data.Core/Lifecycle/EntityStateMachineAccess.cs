using System.Security.Claims;

namespace Koan.Data.Core.Lifecycle;

/// <summary>
/// Evaluates declarative access expressions on entity state-machine transitions against a caller principal.
/// Wired by transport/web layers at startup without coupling <c>Koan.Data.Core</c> to authorization stacks.
/// </summary>
public interface IEntityTransitionAccessEvaluator
{
    void ValidateDeclaration(Type entityType, string verb, string accessExpression);
    bool Allows(Type entityType, string verb, string accessExpression, ClaimsPrincipal? user);
}
