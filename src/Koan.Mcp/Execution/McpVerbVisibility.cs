using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Koan.Mcp.CustomTools;
using Koan.Web.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Mcp.Execution;

/// <summary>
/// SEC-0011: answers "may this caller invoke this entity verb?" for one listing, with the decision the endpoint
/// enforces (<see cref="EntityAuthorization"/> over a scoped <see cref="IAuthorize"/>, as the principal the call
/// would run as). One instance serves one <c>tools/list</c> or resource read and memoizes per (entity, action), so an
/// external PDP rung is asked once per verb.
/// </summary>
internal sealed class McpVerbVisibility : IDisposable
{
    private readonly IServiceScope? _scope;
    private readonly IAuthorize? _authorize;
    private readonly IAccessGateCache? _compiledOnly;
    private readonly ClaimsPrincipal? _user;
    private readonly Dictionary<(MemberInfo Verb, string Action), bool> _memo = new();

    private McpVerbVisibility(IServiceScope? scope, IAccessGateCache? compiledOnly, ClaimsPrincipal? user)
    {
        _scope = scope;
        _authorize = scope?.ServiceProvider.GetService<IAuthorize>();
        _compiledOnly = compiledOnly;
        _user = user is null ? null : EntityRequestContextBuilder.NonHttpPrincipal(user);
    }

    /// <summary>A visibility over the authorization ladder of a fresh scope from <paramref name="scopes"/>. Without a
    /// scope factory (a provider built by its legacy constructor) it falls back to the compiled gate alone.</summary>
    public static McpVerbVisibility For(IServiceScopeFactory? scopes, IAccessGateCache gates, ClaimsPrincipal? user)
        => scopes is null
            ? new McpVerbVisibility(null, gates, user)
            : new McpVerbVisibility(scopes.CreateScope(), null, user);

    /// <summary>A <c>null</c> principal is STDIO local trust and sees every verb.</summary>
    public Task<bool> Allows(Type entityType, EntityEndpointOperationKind operation, CancellationToken ct = default)
        => AllowsAction(entityType, McpEntityGate.ActionFor(operation), ct);

    private async Task<bool> AllowsAction(Type entityType, string action, CancellationToken ct = default)
    {
        if (_user is null) return true;
        if (_memo.TryGetValue((entityType, action), out var known)) return known;

        var allowed = _compiledOnly is not null
            ? AccessGateEvaluator.Evaluate(_compiledOnly.GetOrCompile(entityType).For(action), _user, ownerSatisfied: _user.Identity?.IsAuthenticated == true) is AuthorizeDecision.Allow
            : await EntityAuthorization.Decide(_authorize, _user, action, entityType, ct).ConfigureAwait(false) is null;
        _memo[(entityType, action)] = allowed;
        return allowed;
    }

    /// <summary>Answers whether this caller may invoke an entity tool, checking the entity gate, domain-verb
    /// <c>[Access]</c> policy, and any controller/action <c>[Access]</c> or <c>[RequireScope]</c> gate. A write tool of
    /// an Entity that is read-only on its route is hidden from every caller, STDIO included (DATA-0183).</summary>
    public async Task<bool> Allows(McpEntityRegistration registration, McpToolDefinition tool, CancellationToken ct = default)
    {
        if (McpStoragePolicy.Hides(registration, tool)) return false;
        if (tool.DomainMethod is { } domainMethod)
        {
            if (_user is null) return true;
            var action = McpEntityGate.ActionFor(tool);
            if (domainMethod.GetCustomAttribute<AccessAttribute>(inherit: true) is { } methodAccess)
            {
                // SEC-0043 §5: the entity gate admits first; the verb's own [Access] only narrows that admission.
                if (!await AllowsAction(registration.EntityType, action, ct).ConfigureAwait(false)) return false;
                if (_memo.TryGetValue((domainMethod, action), out var known)) return known;
                var actionGate = AccessGateParser.Parse(domainMethod.Name, methodAccess.Read, methodAccess.Write, methodAccess.Remove, methodAccess.All).For(action);
                var allowed = AccessGateEvaluator.Evaluate(actionGate, _user, ownerSatisfied: _user.Identity?.IsAuthenticated == true) is AuthorizeDecision.Allow;
                _memo[(domainMethod, action)] = allowed;
                return allowed;
            }

            return await AllowsAction(registration.EntityType, action, ct).ConfigureAwait(false);
        }

        if (!await Allows(registration.EntityType, tool.Operation, ct).ConfigureAwait(false)) return false;
        if (tool.ControllerAction is { } actionMethod && ControllerSurface.IsControllerGateJudged(actionMethod, registration.Realization))
        {
            if (!await Allows(actionMethod, McpEntityGate.ActionFor(tool.Operation), ct).ConfigureAwait(false)) return false;
        }
        if (tool.TransitionVerb is not null && !string.IsNullOrWhiteSpace(tool.TransitionAccess) && _user is not null)
        {
            var actionGate = AccessGateParser.ParseValue(tool.TransitionAccess, registration.EntityType.Name, tool.TransitionVerb);
            var grants = _scope?.ServiceProvider.GetService<IAgentGrantStore>();
            var decision = await EntityFloorAuthorizationProvider.EvaluateGate(
                actionGate, registration.EntityType, _user, grants, ct).ConfigureAwait(false);
            if (decision is not AuthorizeDecision.Allow)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The same question of a custom verb, with no resource at hand (ARCH-0141).</summary>
    public async Task<bool> Allows(MethodInfo verb, string action, CancellationToken ct = default)
    {
        if (_user is null) return true;
        if (_memo.TryGetValue((verb, action), out var known)) return known;

        var allowed = _compiledOnly is not null
            ? AccessGateEvaluator.Evaluate(_compiledOnly.GetOrCompile(verb).For(action), _user, ownerSatisfied: _user.Identity?.IsAuthenticated == true) is AuthorizeDecision.Allow
            : await EntityAuthorization.Decide(_authorize, _user, action, verb, ct: ct).ConfigureAwait(false) is null;
        _memo[(verb, action)] = allowed;
        return allowed;
    }

    /// <summary>Whether this caller may reach a custom tool, as far as that is knowable with no resource: the gate, and for a route the part of its
    /// ASP.NET policy that reads only the principal. A policy's own handlers may need what the request addresses, so a tool only they could deny stays listed.</summary>
    public async Task<bool> Allows(McpCustomTool tool, CancellationToken ct = default)
    {
        // read opens no door: each address it reads answers to its own route's gate (AI-0042).
        if (_user is null || tool.Reads) return true;
        if (!await Allows(tool.Method, tool.GateAction, ct).ConfigureAwait(false)) return false;
        if (tool.Route is null || _scope?.ServiceProvider is not { } services || services.GetService<IAuthorizationPolicyProvider>() is not { } policies) return true;
        var policy = await tool.Route.Policy(policies).ConfigureAwait(false);
        var knowable = policy?.Requirements.Where(requirement =>
            requirement is DenyAnonymousAuthorizationRequirement or RolesAuthorizationRequirement or ClaimsAuthorizationRequirement or NameAuthorizationRequirement).ToArray();
        return knowable is not { Length: > 0 }
               || (await services.GetRequiredService<IAuthorizationService>().AuthorizeAsync(_user, null, knowable).ConfigureAwait(false)).Succeeded;
    }

    public async Task<bool> Allows(McpAiWorkTool tool, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(tool);
        if (_user is null) return true;
        if (!await AllowsAction(tool.WorkType, tool.GateAction, ct).ConfigureAwait(false))
        {
            return false;
        }

        if (tool.InputEntityKeyType is not null &&
            !await AllowsAction(tool.InputType, EntityAuthorizeActions.Read, ct).ConfigureAwait(false))
        {
            return false;
        }

        return true;
    }

    public void Dispose() => _scope?.Dispose();
}
