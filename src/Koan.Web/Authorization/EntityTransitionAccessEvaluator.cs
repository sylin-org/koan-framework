using System;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Lifecycle;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Web.Authorization;

/// <summary>
/// The web host's transition access for <c>Entity.Transition(user)</c> and <c>States.AllowedFor</c>: it asks the
/// <see cref="EntityTransitionGate{TEntity}"/> the shared entity endpoint asks for an HTTP or MCP transition (O17), in a
/// scope of its own, so the write ladder, server-side agent grants and the row's access constraint and owner decide the
/// direct transition as they decide the endpoint's.
/// </summary>
internal sealed class EntityTransitionAccessEvaluator(IServiceScopeFactory scopes) : IEntityTransitionAccessEvaluator
{
    public void ValidateDeclaration(Type entityType, string verb, string accessExpression)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);
        ArgumentNullException.ThrowIfNull(accessExpression);
        AccessGateParser.ParseValue(accessExpression, entityType.Name, verb);
    }

    public async ValueTask<Reason?> Decide<TEntity>(TEntity entity, EntityTransitionInfo transition, ClaimsPrincipal user,
        CancellationToken ct)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(transition);
        ArgumentNullException.ThrowIfNull(user);

        await using var scope = scopes.CreateAsyncScope();
        var context = new EntityRequestContext(scope.ServiceProvider, new QueryOptions(), ct, user: user);
        var gate = EntityTransitionGate<TEntity>.For(context, scope.ServiceProvider.GetService<IAuthorize>(), transition.Verb);

        // The endpoint's order: the caller, then whether the row is theirs to reach, then the access on the row.
        if (await gate.Admit().ConfigureAwait(false) is { } denied)
            return Refused<TEntity>(transition, denied);
        if (!gate.Reaches(entity))
            return Absent<TEntity>();
        if (await gate.AdmitRow(entity).ConfigureAwait(false) is { } rowDenied)
            return Refused<TEntity>(transition, rowDenied);
        if (await gate.AdmitRule(entity, transition).ConfigureAwait(false) is { } ruleDenied)
            return Refused<TEntity>(transition, ruleDenied);
        return null;
    }

    private static Reason Absent<TEntity>() => Reason.Absent($"{typeof(TEntity).Name} was not found.");

    private static Reason Refused<TEntity>(EntityTransitionInfo transition, AuthorizeDecision decision) => decision switch
    {
        AuthorizeDecision.Refuse refuse => refuse.Reason,
        AuthorizeDecision.Absent => Absent<TEntity>(),
        _ => Reason.Gated("access", $"Transition '{transition.Verb}' on {typeof(TEntity).Name} is not permitted."),
    };
}
