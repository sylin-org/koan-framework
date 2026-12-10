using System.Reflection;
using System.Text;
using Koan.Core.Composition;
using Koan.Core.Hosting.Registry;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace Koan.Web.Sse;

/// <summary>
/// ARCH-0155 — reports each <see cref="StreamChangesAttribute"/> Entity's change stream as an exposure: the route the stream is
/// mapped under, and the Entity's read gate, which is the action every stream admits its caller for.
/// </summary>
internal static class StreamChangesExposure
{
    public static void Report(
        KoanCompositionBuilder composition,
        IActionDescriptorCollectionProvider actions,
        IAccessGateCache gates,
        AuthorizeDefault fallback)
    {
        var controllerPrefixes = new Dictionary<Type, string>();
        foreach (var action in actions.ActionDescriptors.Items.OfType<ControllerActionDescriptor>())
        {
            var controller = action.ControllerTypeInfo.AsType();
            if (EntityOperation.EntityOf(controller) is not { } entity || controllerPrefixes.ContainsKey(entity)) continue;
            if (Prefix(action, controller) is { Length: > 0 } prefix) controllerPrefixes[entity] = prefix;
        }

        var streamed = KoanRegistry.GetDiscoveredImplementors(typeof(IEntity)).Concat(controllerPrefixes.Keys)
            .Where(type => type is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false }
                           && type.IsDefined(typeof(StreamChangesAttribute), inherit: true))
            .Distinct();
        foreach (var entity in streamed)
        {
            var attribute = entity.GetCustomAttribute<StreamChangesAttribute>(inherit: true)!;
            composition.AddExposure(
                KoanExposure.Sse,
                "GET " + Route(entity, attribute, controllerPrefixes),
                entity.Name,
                EntityAuthorizeActions.Read,
                ExposureGate.Of(fallback, gates.GetOrCompile(entity).For(EntityAuthorizeActions.Read)));
        }
    }

    private static string? Prefix(ControllerActionDescriptor action, Type controller)
    {
        if (controller.GetCustomAttribute<Microsoft.AspNetCore.Mvc.RouteAttribute>(inherit: true)?.Template is { Length: > 0 } route)
            return route.Replace("[controller]", action.ControllerName, StringComparison.OrdinalIgnoreCase).Trim('/');
        return action.MethodInfo.Name == nameof(EntityReadController<IEntity>.GetCollection) && action.AttributeRouteInfo?.Template is { Length: > 0 } template
            ? template.Trim('/')
            : null;
    }

    private static string Route(Type entity, StreamChangesAttribute attribute, IReadOnlyDictionary<Type, string> prefixes)
    {
        if (!string.IsNullOrWhiteSpace(attribute.Route)) return "/" + attribute.Route.Trim().TrimStart('/');
        if (prefixes.TryGetValue(entity, out var prefix)) return "/" + prefix.Trim('/') + "/stream";

        var kebab = new StringBuilder(entity.Name.Length + 4);
        foreach (var c in entity.Name)
        {
            if (char.IsUpper(c) && kebab.Length > 0 && kebab[^1] != '-') kebab.Append('-');
            kebab.Append(char.ToLowerInvariant(c));
        }

        return $"/api/{kebab}/stream";
    }
}
