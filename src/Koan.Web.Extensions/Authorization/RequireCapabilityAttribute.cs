using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Koan.Web.Hooks;

using Koan.Web.Authorization;
using Koan.Web.Controllers;

namespace Koan.Web.Extensions.Authorization;

/// <summary>
/// Enforces capability authorization on capability controller actions through the unified SEC-0002
/// <see cref="IAuthorize"/> seam: the capability action + the controller's entity type become an
/// <see cref="AuthorizeRequest"/>, which the <see cref="PolicyAuthorizationProvider"/> resolves via the
/// WEB-0047 (Entity → Defaults → DefaultBehavior) logic. The module registers that provider with the reference, so an
/// action with no policy is denied (WEB-0083). Truly async — no sync-over-async.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class RequireCapabilityAttribute : Attribute, IAsyncAuthorizationFilter
{
    private readonly string _action;

    public RequireCapabilityAttribute(string capabilityAction)
    {
        _action = capabilityAction;
    }

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var authorize = context.HttpContext.RequestServices.GetRequiredService<IAuthorize>();

        var cad = context.ActionDescriptor as ControllerActionDescriptor;
        var entityType = EntityOf(cad?.ControllerTypeInfo?.AsType() ?? typeof(object));

        var decision = await authorize.Authorize(new AuthorizeRequest
        {
            Subject = context.HttpContext.User,
            Action = _action,
            Resource = entityType,
        });

        // Capability gates never Challenge (the policy provider returns Allow/Forbid) — treat non-Allow as 403.
        if (decision is not AuthorizeDecision.Allow)
        {
            // The provider's reason names option paths and policies: it belongs in the log, not in the caller's 403 body.
            context.HttpContext.RequestServices.GetService<ILoggerFactory>()
                ?.CreateLogger<RequireCapabilityAttribute>()
                .LogWarning("Capability '{Action}' refused for entity '{Entity}': {Reason}", _action, entityType.FullName,
                    (decision as AuthorizeDecision.Forbid)?.Reason ?? "no policy admitted it");
            context.Result = new Problem(StatusCodes.Status403Forbidden, $"Capability '{_action}' is not permitted for {entityType.Name}.").ToResult();
        }
    }

    // The entity a capability controller governs: the first generic argument of the nearest closed base, since an
    // application's `TodoAuditController : EntityAuditController<Todo>` is not itself generic and policy maps by entity.
    private static Type EntityOf(Type controller)
    {
        for (var type = controller; type is not null; type = type.BaseType)
        {
            if (type.IsConstructedGenericType) return type.GetGenericArguments()[0];
        }
        return controller;
    }
}
