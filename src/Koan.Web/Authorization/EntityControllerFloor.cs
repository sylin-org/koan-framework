using System.Reflection;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Authorization;

namespace Koan.Web.Authorization;

/// <summary>
/// SEC-0043 — what an <c>[Authorize]</c> on an entity controller means to the entity's gate. ASP.NET reads it only as endpoint metadata on
/// that controller's REST route, so MCP, SSE and search, which reach the same Entity through the gate, would not see it. A bare
/// <c>[Authorize]</c> on the class says "authenticated" and is lowered into the entity's gate for every action the Entity does not declare;
/// anything the gate cannot express (roles, a policy, authentication schemes, or a declaration on one overridden operation) stops the host at
/// start, naming the controller and the remedy. A custom action the controller adds keeps its own <c>[Authorize]</c>.
/// </summary>
internal static class EntityControllerFloor
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    /// <summary>The entity whose gate lowers <paramref name="controller"/>'s bare class-level <c>[Authorize]</c>, or null where the controller
    /// is no entity controller or declares none. Throws <see cref="AccessGateException"/> for a declaration the gate cannot express.</summary>
    public static Type? Lower(Type controller)
    {
        if (controller.ContainsGenericParameters || EntityOperation.EntityOf(controller) is not { } entity) return null;

        foreach (var operation in controller.GetMethods(Declared))
            if (EntityOperation.IsEntityOperation(operation) && operation.IsDefined(typeof(AuthorizeAttribute), inherit: false))
                throw new AccessGateException(
                    $"[Authorize] on {controller.Name}.{operation.Name} guards only this controller's REST route: MCP, SSE and search reach " +
                    $"{entity.Name} through its gate and would not see it. Declare it on the Entity with [Access(...)] " +
                    "(for example [Access(remove: \"authenticated\")]), or on the override as [Access(...)].");

        var authorize = controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true).ToArray();
        if (authorize.Length == 0) return null;

        foreach (var attribute in authorize)
        {
            var declared = Unexpressible(attribute);
            if (declared is not null)
                throw new AccessGateException(
                    $"[Authorize({declared})] on {controller.Name} guards only this controller's REST route: MCP, SSE and search reach " +
                    $"{entity.Name} through its gate and would not see it. Declare it on the Entity with [Access(...)] " +
                    "(for example [Access(all: \"is:admin\")]), [RequireScope(...)], or an " +
                    $"EntityAccess<{entity.Name}> realization. A bare [Authorize] is lowered into the gate as \"authenticated\".");
        }

        // ASP.NET lets [AllowAnonymous] on the same class win over [Authorize].
        return controller.IsDefined(typeof(AllowAnonymousAttribute), inherit: true) ? null : entity;
    }

    private static string? Unexpressible(AuthorizeAttribute attribute)
    {
        if (!string.IsNullOrWhiteSpace(attribute.Roles)) return $"Roles = \"{attribute.Roles}\"";
        if (!string.IsNullOrWhiteSpace(attribute.Policy)) return $"Policy = \"{attribute.Policy}\"";
        if (!string.IsNullOrWhiteSpace(attribute.AuthenticationSchemes)) return $"AuthenticationSchemes = \"{attribute.AuthenticationSchemes}\"";
        return null;
    }
}
