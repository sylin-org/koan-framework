using System.Collections.Concurrent;
using System.Reflection;
using Koan.Data.Abstractions.Filtering;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Analytics.Web.Controllers;

/// <summary>
/// Shared Web authorization and row-scope resolution for analytics doors (SEC-0042).
/// Mirrors <c>EntityController</c>'s <see cref="EntityRequestContextBuilder"/> + <see cref="EntityAuthorization.Decide(IAuthorize?, System.Security.Claims.ClaimsPrincipal, string, Type, CancellationToken)"/>
/// + <see cref="IEntityHookPipeline{TEntity}.BuildOptions"/> / <see cref="EntityAccess{TEntity}.Constrain"/> ladder.
/// </summary>
internal static class AnalyticsAccessGuard
{
    private static readonly ConcurrentDictionary<Type, Func<HttpContext, CancellationToken, Task<(IActionResult? Denied, Filter? ScopeFilter)>>>
        ReadScopeResolvers = new();

    private static readonly MethodInfo AuthorizeAndScopeReadTypedMethod =
        typeof(AnalyticsAccessGuard).GetMethod(
            nameof(AuthorizeAndScopeReadAsync),
            1,
            BindingFlags.Static | BindingFlags.NonPublic,
            binder: null,
            [typeof(HttpContext), typeof(CancellationToken)],
            modifiers: null)!;

    internal static EntityRequestContext BuildContext(HttpContext http, CancellationToken ct)
    {
        var services = http.RequestServices;
        var builder = services.GetService<EntityRequestContextBuilder>()
            ?? new EntityRequestContextBuilder(services);
        return builder.Build(new QueryOptions(), ct, http);
    }

    internal static async Task<IActionResult?> AuthorizeActionAsync(
        HttpContext http,
        Type entityType,
        string action,
        CancellationToken ct)
    {
        var context = BuildContext(http, ct);
        if (context.AuthenticationRejected)
            return DeniedResult(http, AuthorizeDecision.Challenged());

        var authorize = http.RequestServices.GetService<IAuthorize>();
        if (await EntityAuthorization.Decide(authorize, context.User, action, entityType, ct).ConfigureAwait(false) is { } denied)
            return DeniedResult(http, denied);

        return null;
    }

    internal static Task<(IActionResult? Denied, Filter? ScopeFilter)> AuthorizeAndScopeReadAsync(
        HttpContext http,
        Type entityType,
        CancellationToken ct)
    {
        var resolver = ReadScopeResolvers.GetOrAdd(entityType, static type =>
        {
            var closed = AuthorizeAndScopeReadTypedMethod.MakeGenericMethod(type);
            return closed.CreateDelegate<Func<HttpContext, CancellationToken, Task<(IActionResult? Denied, Filter? ScopeFilter)>>>();
        });
        return resolver(http, ct);
    }

    internal static async Task<(IActionResult? Denied, Filter? ScopeFilter)> AuthorizeAndScopeReadAsync<TEntity>(
        HttpContext http,
        CancellationToken ct)
        where TEntity : class
    {
        var context = BuildContext(http, ct);
        if (context.AuthenticationRejected)
            return (DeniedResult(http, AuthorizeDecision.Challenged()), null);

        var authorize = http.RequestServices.GetService<IAuthorize>();
        if (await EntityAuthorization.Decide(authorize, context.User, EntityAuthorizeActions.Read, typeof(TEntity), ct).ConfigureAwait(false) is { } denied)
            return (DeniedResult(http, denied), null);

        return await ResolveReadScopeAsync<TEntity>(http, context).ConfigureAwait(false);
    }

    internal static async Task<(IActionResult? ShortCircuit, Filter? ScopeFilter)> ResolveReadScopeAsync<TEntity>(
        HttpContext http,
        EntityRequestContext? existingContext = null,
        CancellationToken ct = default)
        where TEntity : class
    {
        var context = existingContext ?? BuildContext(http, ct);
        var services = http.RequestServices;
        var pipeline = services.GetService<IEntityHookPipeline<TEntity>>();
        if (pipeline is not null)
        {
            var hookContext = pipeline.CreateContext(context);
            if (!await pipeline.BuildOptions(hookContext, context.Options).ConfigureAwait(false))
            {
                var shortCircuit = hookContext.ShortCircuitPayload as IActionResult
                    ?? DeniedResult(http, AuthorizeDecision.Forbidden("Request blocked by entity hook pipeline."));
                return (shortCircuit, null);
            }
        }

        if (context.Options.Filter is null)
        {
            var accessor = services.GetService<EntityAccess<TEntity>>();
            if (accessor is not null)
            {
                accessor.Bind(context);
                var accessFilter = new AccessFilter<TEntity>();
                accessor.Constrain(accessFilter, AccessAction.Read);
                context.Options.Filter = accessFilter.Filter;
            }
        }

        return (null, Filter.Snapshot(context.Options.Filter));
    }

    internal static IActionResult DeniedResult(HttpContext http, AuthorizeDecision decision) => decision switch
    {
        AuthorizeDecision.Refuse refuse => Answers.Refused(http, refuse.Reason),
        AuthorizeDecision.Absent => new Problem(StatusCodes.Status404NotFound, Answers.Nothing).ToResult(),
        AuthorizeDecision.Challenge => new Problem(StatusCodes.Status401Unauthorized, "Sign in to do this.").ToResult(),
        _ => new Problem(StatusCodes.Status403Forbidden, "This isn't open to you.").ToResult(),
    };
}
