using System.Reflection;
using System.Text;
using Koan.Core.Composition;
using Koan.Data.Abstractions;
using Koan.Data.Core.Lifecycle;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Web.Authorization;

/// <summary>ARCH-0146 — what a routed action declares of who may reach it, read from the action and the class it is reached through: a gate,
/// which is <see cref="AccessAttribute"/>, <see cref="RequireScopeAttribute"/> or an application's <see cref="AccessAttribute{TNeed}"/>; or
/// <see cref="OpenAttribute"/>; or nothing.</summary>
internal static class RouteAccess
{
    /// <summary>Whether <paramref name="action"/>, reached through <paramref name="controller"/>, declares a gate, so it is judged before
    /// anything is bound. An operation an <see cref="EntityController{TEntity}"/> answers is judged by its entity's own gate, and also by a
    /// gate its override declares, or, on a declared controller, its class (WEB-0087), whether or not it is a tool.</summary>
    public static bool Judged(MethodInfo action, Type controller)
        => IsEntityOperation(action)
            ? Gates(action) || EntityOperation.IsDeclared(controller) && Gates(controller)
            : Gates(action) || Gates(controller) || CommandEndpointRegistry.CommandTypeOf(controller) is { } command && Gates(command);

    /// <summary>Whether <paramref name="action"/> says who may reach it: a gate, or <see cref="OpenAttribute"/>.</summary>
    public static bool Declared(MethodInfo action, Type controller)
        => IsEntityOperation(action) || Gates(action) || Gates(controller)
           || action.IsDefined(typeof(OpenAttribute), inherit: true) || controller.IsDefined(typeof(OpenAttribute), inherit: true)
           || CommandEndpointRegistry.CommandTypeOf(controller) is { } command
              && (Gates(command) || command.IsDefined(typeof(OpenAttribute), inherit: true));

    /// <summary>Whether <paramref name="member"/> itself declares a gate.</summary>
    public static bool Gates(MemberInfo member)
        => member.IsDefined(typeof(AccessAttribute), inherit: true)
           || member.IsDefined(typeof(RequireScopeAttribute), inherit: true)
           || member.GetCustomAttributes(inherit: true).Any(attribute => Typed(attribute.GetType()));

    private static bool Typed(Type? type)
    {
        for (; type is not null && type != typeof(Attribute); type = type.BaseType)
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(AccessAttribute<>)) return true;
        return false;
    }

    internal static bool IsEntityOperation(MethodInfo action) => EntityOperation.IsEntityOperation(action);

    /// <summary>The gate action (<see cref="EntityAuthorizeActions"/>) an Entity operation is asked for: the read, write and remove split every door shares.</summary>
    public static string ActionOf(MethodInfo action) => action.Name switch
    {
        nameof(EntityBulkController<IEntity>.DeleteMany)
            or nameof(EntityBulkController<IEntity>.DeleteByQuery)
            or nameof(EntityBulkController<IEntity>.DeleteAll)
            or nameof(EntityWriteController<IEntity>.Delete) => EntityAuthorizeActions.Remove,
        nameof(EntityReadController<IEntity>.GetCollection)
            or nameof(EntityReadController<IEntity>.Query)
            or nameof(EntityReadController<IEntity>.GetNew)
            or nameof(EntityReadController<IEntity>.Search)
            or nameof(EntityReadController<IEntity>.GetById) => EntityAuthorizeActions.Read,
        _ => EntityAuthorizeActions.Write,
    };

    /// <summary>The gate action an action that is no Entity operation is asked for, by the HTTP method that reaches it.</summary>
    public static string ActionOf(string httpMethod) => httpMethod.ToUpperInvariant() switch
    {
        "GET" or "HEAD" or "OPTIONS" => EntityAuthorizeActions.Read,
        "DELETE" => EntityAuthorizeActions.Remove,
        _ => EntityAuthorizeActions.Write,
    };
}

/// <summary>ARCH-0146 — stops the host at start, where the application turned it on (<see cref="AuthorizeOptions.RoutesDeclareAccess"/>), over
/// a routed action of its own that says nothing of who may reach it, since a route that forgets its gate would answer everyone. A controller a
/// Koan module brings answers for itself: a module is told from the application by composition, as an assembly that contributes an active
/// <c>KoanModule</c> and is not the application (ARCH-0155), not by a stamp every project that references Koan carries.</summary>
internal sealed class RouteAccessStartCheck(
    IOptions<AuthorizeOptions> options,
    IActionDescriptorCollectionProvider actions,
    IServiceProvider services,
    IEnumerable<IEntityStateMachineCatalog>? stateMachines = null) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (stateMachines is not null)
        {
            var failures = new List<string>();
            foreach (var catalog in stateMachines)
            {
                foreach (var machine in catalog.StateMachines)
                {
                    foreach (var transition in machine.Transitions)
                    {
                        if (transition.Access is null) continue;
                        try
                        {
                            AccessGateParser.ParseValue(transition.Access, machine.EntityType.Name, transition.Verb);
                        }
                        catch (AccessGateException ex)
                        {
                            failures.Add(ex.Message);
                        }
                    }
                }
            }

            if (failures.Count > 0)
            {
                var sb = new StringBuilder();
                sb.Append(failures.Count).AppendLine(" malformed state transition access declaration(s) found at boot:");
                foreach (var failure in failures) sb.Append("  • ").AppendLine(failure);
                throw new AccessGateException(sb.ToString());
            }
        }

        if (!options.Value.RoutesDeclareAccess) return Task.CompletedTask;
        var undeclared = actions.ActionDescriptors.Items.OfType<ControllerActionDescriptor>()
            .Where(action => !KoanApplicationAssembly.IsModule(services, (Controllers.CommandEndpointRegistry.CommandTypeOf(action.ControllerTypeInfo.AsType()) ?? action.ControllerTypeInfo.AsType()).Assembly)
                             && !RouteAccess.Declared(action.MethodInfo, action.ControllerTypeInfo.AsType()))
            .Select(action => $"{action.ControllerTypeInfo.Name}.{action.MethodInfo.Name}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (undeclared.Length > 0)
            throw new InvalidOperationException($"{string.Join(", ", undeclared)} say nothing of who may reach them, so each would answer everyone. " +
                "Declare a gate on the action or its class, such as [Access(...)] or your own AccessAttribute<TNeed>, or [Open(\"why\")] where nothing judges it.");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
