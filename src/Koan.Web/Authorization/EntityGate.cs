using System.Security.Claims;
using Koan.Data.Abstractions;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Web.Authorization;

/// <summary>
/// SEC-0043: the entity gate, the one home of the access ladder of an entity operation: the request's rejected credentials,
/// then the <see cref="IAuthorize"/> ladder for the action (decided once per request and action), then the Entity's
/// <see cref="EntityAccess{TEntity}"/> row constraints and stamps, which the issued <see cref="Admitted{TEntity}"/> carries.
/// The shared entity endpoint asks <see cref="Admit{TEntity}(EntityRequestContext, IAuthorize?, string)"/> with its own
/// request; every other projection asks <see cref="IEntityGate.Admit{TEntity}"/>.
/// </summary>
internal sealed class EntityGate(
    IServiceProvider services,
    IAuthorize? authorize = null,
    IHttpContextAccessor? http = null) : IEntityGate
{
    public async Task<Admission<TEntity>> Admit<TEntity>(ClaimsPrincipal principal, string action, CancellationToken ct = default)
        where TEntity : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        var builder = services.GetService<EntityRequestContextBuilder>() ?? new EntityRequestContextBuilder(services);
        var current = http?.HttpContext;
        // The request's own caller keeps what its connection says (origin, rejected credentials); any other principal is a
        // non-HTTP caller, stamped as one.
        var context = current is not null && ReferenceEquals(current.User, principal)
            ? builder.Build(new QueryOptions(), ct, current, principal)
            : builder.Build(new QueryOptions(), ct, httpContext: null, user: principal);
        return await Issue<TEntity>(context, authorize, action, prepareFields: true).ConfigureAwait(false);
    }

    /// <summary>The ladder for one entity request, as the shared endpoint asks it: the decision is kept on the request, so
    /// asking again for the same action does not run the ladder twice. Fields are the endpoint's to prepare per operation.</summary>
    internal static Task<Admission<TEntity>> Admit<TEntity>(EntityRequestContext context, IAuthorize? authorize, string action)
        where TEntity : class, IEntity
        => Issue<TEntity>(context, authorize, action, prepareFields: false);

    internal static async Task<Admission<TEntity>> Issue<TEntity>(EntityRequestContext context, IAuthorize? authorize,
        string action, bool prepareFields)
        where TEntity : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(context);
        if (await EntityAuthorization.Decide(context, authorize, action, typeof(TEntity)).ConfigureAwait(false) is { } refused)
            return Admission<TEntity>.Refuse(refused);

        if (prepareFields && context.FieldAccess is null)
        {
            context.BindFieldAccess(await FieldAccess.Prepare(typeof(TEntity), context.Services, context.User,
                context.CancellationToken).ConfigureAwait(false));
        }

        return Admission<TEntity>.Admit(new Admitted<TEntity>(context, authorize, action));
    }
}
