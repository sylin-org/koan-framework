using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Koan.Core.Security;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Lifecycle;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Web.Authorization;

/// <summary>
/// O17: the one access decision of an entity state transition for a principal. The shared entity endpoint asks it for
/// an HTTP or MCP transition, and the host's <see cref="IEntityTransitionAccessEvaluator"/> asks it for
/// <c>Entity.Transition(user)</c>, so one transition has one answer on every surface. It decides in the order the
/// endpoint reveals: the entity's write ladder (<see cref="IAuthorize"/>) and, when every rule of the verb declares
/// <c>[Access]</c>, that access at the coarse gate; then on the row the <see cref="EntityAccess{TEntity}"/> update
/// constraint and the declared access with its <c>owner</c> term bound to the row. A denied token is re-evaluated with
/// the subject's server-side agent grants (SEC-0005) at both gates.
/// </summary>
internal sealed class EntityTransitionGate<TEntity> where TEntity : class
{
    private readonly EntityRequestContext _context;
    private readonly IAuthorize? _authorize;
    private readonly IAgentGrantStore? _grants;
    private readonly string _verb;
    private readonly string[] _declared;

    private EntityTransitionGate(EntityRequestContext context, IAuthorize? authorize, string verb,
        IReadOnlyList<(IEntityStateMachineMetadata Machine, EntityTransitionInfo Transition)> matching)
    {
        _context = context;
        _authorize = authorize;
        _verb = verb;
        Matching = matching;
        _grants = context.Services.GetService<IAgentGrantStore>();
        Accessor = EntityAccess<TEntity>.For(context);
        Constraint = Accessor?.Constraint(AccessAction.Update);
        // When every rule of the verb declares access, the caller is decided before the row is read, so a denied caller
        // learns nothing of the row; otherwise the rule the row's state matches decides.
        _declared = matching.Count > 0 && matching.All(x => !string.IsNullOrWhiteSpace(x.Transition.Access))
            ? matching.Select(x => x.Transition.Access!).Distinct(StringComparer.Ordinal).ToArray()
            : [];
    }

    /// <summary>The gate of <paramref name="verb"/> for the principal of <paramref name="context"/>, over every rule of
    /// the verb the host's state machines declare for <typeparamref name="TEntity"/>.</summary>
    public static EntityTransitionGate<TEntity> For(EntityRequestContext context, IAuthorize? authorize, string verb)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);
        var matching = context.Services.GetServices<IEntityStateMachineCatalog>()
            .Where(c => c.EntityType == typeof(TEntity))
            .SelectMany(c => c.StateMachines)
            .SelectMany(m => m.Transitions
                .Where(t => string.Equals(t.Verb, verb, StringComparison.OrdinalIgnoreCase))
                .Select(t => (Machine: m, Transition: t)))
            .ToList();
        return new EntityTransitionGate<TEntity>(context, authorize, verb, matching);
    }

    /// <summary>Every declared rule of the verb, with the state machine that declares it.</summary>
    public IReadOnlyList<(IEntityStateMachineMetadata Machine, EntityTransitionInfo Transition)> Matching { get; }

    /// <summary>True when every rule of the verb declares access, so <see cref="Admit"/> decided it before the row.</summary>
    public bool EveryRuleDeclared => _declared.Length > 0;

    /// <summary>The entity's bound access realization, or <c>null</c> when it declares none.</summary>
    public EntityAccess<TEntity>? Accessor { get; }

    /// <summary>The realization's update constraint (row predicate and owner stamps), or <c>null</c>.</summary>
    public AccessFilter<TEntity>? Constraint { get; }

    /// <summary>Before the row is read: the entity's write ladder, then the access every rule declares. <c>null</c> admits.</summary>
    public async Task<AuthorizeDecision?> Admit()
    {
        if (await EntityAuthorization.Decide(_context, _authorize, EntityAuthorizeActions.Write, typeof(TEntity))
                .ConfigureAwait(false) is { } denied)
            return denied;

        AuthorizeDecision? last = null;
        foreach (var expression in _declared)
        {
            var decision = await EntityFloorAuthorizationProvider.EvaluateGate(
                Parse(expression), typeof(TEntity), _context.User, _grants, _context.CancellationToken).ConfigureAwait(false);
            if (decision is AuthorizeDecision.Allow) return null;
            last = decision;
        }

        return last;
    }

    /// <summary>True when the update constraint admits <paramref name="row"/>; a row it excludes is absent to the caller.</summary>
    public bool Reaches(TEntity row)
        => Constraint?.Filter is not { } filter || InMemoryFilterEvaluator.Compile<TEntity>(filter)(row);

    /// <summary>On the row, before its state is matched: the access every rule declares, owner bound to the row.</summary>
    public Task<AuthorizeDecision?> AdmitRow(TEntity row) => AnyAdmits(_declared, row);

    /// <summary>On the row, once its state matched <paramref name="rule"/>: that rule's own access, whenever it declares
    /// one. <see cref="AdmitRow"/> only decided that some rule of the verb admits the caller, so two rules of one verb
    /// in different states never borrow each other's access.</summary>
    public Task<AuthorizeDecision?> AdmitRule(TEntity row, EntityTransitionInfo rule)
        => string.IsNullOrWhiteSpace(rule.Access)
            ? Task.FromResult<AuthorizeDecision?>(null)
            : AnyAdmits([rule.Access], row);

    private async Task<AuthorizeDecision?> AnyAdmits(IReadOnlyList<string> expressions, TEntity row)
    {
        AuthorizeDecision? last = null;
        foreach (var expression in expressions)
        {
            var decision = await OnRow(expression, row).ConfigureAwait(false);
            if (decision is AuthorizeDecision.Allow) return null;
            last = decision;
        }

        return last;
    }

    private async Task<AuthorizeDecision> OnRow(string expression, TEntity row)
    {
        var actionGate = Parse(expression);
        var subject = _context.User;
        var ct = _context.CancellationToken;
        if (!actionGate.AnyOf.Any(b => b.RequiresOwner))
            return await EntityFloorAuthorizationProvider.EvaluateGate(actionGate, typeof(TEntity), subject, _grants, ct)
                .ConfigureAwait(false);

        var ownerSatisfied = Accessor?.OwnerExpression is { } ownerExpr
            ? ownerExpr.Compile()(row)
            : subject.Identity?.IsAuthenticated == true;
        var decision = AccessGateEvaluator.Evaluate(actionGate, subject, ownerSatisfied);
        if (decision is AuthorizeDecision.Allow) return decision;

        var subjectId = AuthSubject.Id(subject);
        if (_grants is not null && subjectId is not null)
        {
            var caps = await _grants.ActiveCapabilities(subjectId, typeof(TEntity).Name, ct).ConfigureAwait(false);
            if (caps.Count > 0)
            {
                var regrant = AccessGateEvaluator.Evaluate(actionGate, GrantClaims.Enrich(subject, caps), ownerSatisfied);
                if (regrant is AuthorizeDecision.Allow) return regrant;
            }
        }

        return decision;
    }

    private ActionGate Parse(string expression) => AccessGateParser.ParseValue(expression, typeof(TEntity).Name, _verb);
}
