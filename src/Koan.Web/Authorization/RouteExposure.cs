using System.Reflection;
using Koan.Core.Composition;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace Koan.Web.Authorization;

/// <summary>
/// ARCH-0155 — reports every routed controller action as an exposure: its address, the Entity and action it projects, and the
/// effective gate. An Entity operation is judged by the Entity's gate as <see cref="IAccessGateCache"/> compiles it, and by a gate
/// its override declares (<see cref="RouteAccess.Judged"/>); any other action by the gate it declares, <c>[Open]</c>, or ASP.NET's
/// <c>[Authorize]</c>. Nothing here re-derives a decision: it asks the cache the request path asks.
/// </summary>
internal static class RouteExposure
{
    public static void Report(
        KoanCompositionBuilder composition,
        IActionDescriptorCollectionProvider actions,
        IAccessGateCache gates,
        AuthorizeDefault fallback)
    {
        foreach (var action in actions.ActionDescriptors.Items.OfType<ControllerActionDescriptor>())
        {
            var controller = action.ControllerTypeInfo.AsType();
            var method = action.MethodInfo;
            var template = action.AttributeRouteInfo?.Template ?? $"{action.ControllerName}/{action.ActionName}";
            var verbs = action.EndpointMetadata.OfType<HttpMethodMetadata>().FirstOrDefault()?.HttpMethods.ToArray() is { Length: > 0 } declared
                ? declared
                : new[] { "ANY" };

            foreach (var verb in verbs)
            {
                var entity = EntityOperation.EntityOf(controller);
                var isEntityOperation = entity is not null && RouteAccess.IsEntityOperation(method);
                var gateAction = isEntityOperation ? RouteAccess.ActionOf(method) : RouteAccess.ActionOf(verb);
                var gate = isEntityOperation
                    ? ExposureGate.Of(
                        fallback,
                        gates.GetOrCompile(entity!).For(gateAction),
                        RouteAccess.Judged(method, controller) ? gates.GetOrCompile(method).For(gateAction) : null)
                    : Custom(action, method, controller, gates, gateAction);
                composition.AddExposure(KoanExposure.Http, $"{verb} /{template.TrimStart('/')}", entity?.Name, gateAction, gate);
            }
        }
    }

    // An action that is no Entity operation answers to a gate it declares, to [Open], or to ASP.NET; nothing declared leaves it open.
    private static string Custom(ControllerActionDescriptor action, MethodInfo method, Type controller, IAccessGateCache gates, string gateAction)
    {
        if (RouteAccess.Judged(method, controller)) return ExposureGate.Of(AuthorizeDefault.Allow, gates.GetOrCompile(method).For(gateAction));
        var metadata = action.EndpointMetadata;
        return metadata.OfType<IAuthorizeData>().Any() && !metadata.OfType<IAllowAnonymous>().Any()
            ? ExposureGate.Authenticated
            : KoanExposure.OpenGate;
    }
}
