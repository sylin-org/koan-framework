using System;
using System.Security.Claims;
using Koan.Data.Core.Lifecycle;
using Koan.Web.Hooks;

namespace Koan.Web.Authorization;

/// <summary>
/// Evaluates <c>[Access]</c>-grammar expressions declared on entity state machine transitions
/// (<see cref="EntityTransitionInfo.Access"/>) using the canonical <see cref="AccessGateParser"/> and
/// <see cref="AccessGateEvaluator"/>.
/// </summary>
internal sealed class EntityTransitionAccessEvaluator : IEntityTransitionAccessEvaluator
{
    public void ValidateDeclaration(Type entityType, string verb, string accessExpression)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);
        ArgumentNullException.ThrowIfNull(accessExpression);
        AccessGateParser.ParseValue(accessExpression, entityType.Name, verb);
    }

    public bool Allows(Type entityType, string verb, string accessExpression, ClaimsPrincipal? user)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);
        ArgumentNullException.ThrowIfNull(accessExpression);
        var gate = AccessGateParser.ParseValue(accessExpression, entityType.Name, verb);
        var principal = user ?? new ClaimsPrincipal(new ClaimsIdentity());
        var ownerSatisfied = principal.Identity?.IsAuthenticated == true;
        return AccessGateEvaluator.Evaluate(gate, principal, ownerSatisfied) is AuthorizeDecision.Allow;
    }
}
