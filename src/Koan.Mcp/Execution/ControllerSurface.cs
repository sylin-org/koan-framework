using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Endpoints;
using Microsoft.AspNetCore.Mvc;

namespace Koan.Mcp.Execution;

/// <summary>
/// Inspects an <see cref="EntityReadController{TEntity}"/> subclass to determine which entity operations
/// it exposes, which action method backs each operation (for <c>[Writes]</c> and gate checks), and
/// whether <c>[Declared]</c> + <c>[Tool]</c> already owns the surface via <c>RouteTools</c>.
/// </summary>
internal sealed class ControllerSurface
{
    public Type ControllerType { get; }
    public bool IsDeclaredWithTool { get; }
    public bool IsRestrictedToOverrides { get; }
    public IReadOnlyDictionary<EntityEndpointOperationKind, MethodInfo> Operations { get; }
    public MethodInfo? SearchAction { get; }

    private ControllerSurface(
        Type controllerType,
        bool isDeclaredWithTool,
        bool isRestrictedToOverrides,
        IReadOnlyDictionary<EntityEndpointOperationKind, MethodInfo> operations,
        MethodInfo? searchAction)
    {
        ControllerType = controllerType;
        IsDeclaredWithTool = isDeclaredWithTool;
        IsRestrictedToOverrides = isRestrictedToOverrides;
        Operations = operations;
        SearchAction = searchAction;
    }

    public static ControllerSurface Inspect(Type controllerType)
    {
        ArgumentNullException.ThrowIfNull(controllerType);

        var isDeclared = EntityOperation.IsDeclared(controllerType);
        var hasClassTool = controllerType.IsDefined(typeof(ToolAttribute), inherit: false);
        var isExplicit = controllerType.IsDefined(typeof(ExplicitEndpointsAttribute), inherit: true);
        var restrictedToOverrides = isDeclared || isExplicit;

        var operations = new Dictionary<EntityEndpointOperationKind, MethodInfo>();
        MethodInfo? putFallback = null;
        MethodInfo? searchAction = null;

        foreach (var method in controllerType.GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (method.IsDefined(typeof(NonActionAttribute), inherit: true)) continue;

            if (restrictedToOverrides && IsInheritedControllerAction(method))
            {
                continue;
            }

            // On a [Declared] or [ExplicitEndpoints] controller without class-level [Tool], an overridden
            // action carrying its own [Tool] is already projected by RouteTools.
            if (restrictedToOverrides && !hasClassTool && method.IsDefined(typeof(ToolAttribute), inherit: false))
            {
                continue;
            }

            var baseName = method.GetBaseDefinition().Name;
            if (baseName == nameof(EntityReadController<IEntity>.Search))
            {
                searchAction = method;
                continue;
            }

            if (baseName == nameof(EntityWriteController<IEntity>.Put))
            {
                putFallback = method;
                continue;
            }

            if (TryMapOperation(baseName, out var kind))
            {
                operations.TryAdd(kind, method);
            }
        }

        if (putFallback is not null && !operations.ContainsKey(EntityEndpointOperationKind.Upsert))
        {
            operations[EntityEndpointOperationKind.Upsert] = putFallback;
        }

        return new ControllerSurface(
            controllerType,
            isDeclared && hasClassTool,
            restrictedToOverrides,
            operations,
            searchAction);
    }

    public static bool HasGate(MemberInfo? member)
    {
        if (member is null) return false;
        if (member.IsDefined(typeof(AccessAttribute), inherit: true)) return true;
        if (member.IsDefined(typeof(RequireScopeAttribute), inherit: true)) return true;
        foreach (var attr in member.GetCustomAttributes(inherit: true))
        {
            for (var type = attr.GetType(); type is not null && type != typeof(Attribute); type = type.BaseType)
            {
                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(AccessAttribute<>))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Mirrors <c>RouteAccess.Judged</c> for entity operations and adds class-level gate awareness
    /// so controller-level <c>[Access]</c> / <c>[RequireScope]</c> is enforced on MCP as well.
    /// </summary>
    public static bool IsControllerGateJudged(MethodInfo? action, Type? controller)
        => HasGate(action) || HasGate(controller);

    private static bool IsInheritedControllerAction(MethodInfo method)
    {
        if (EntityOperation.IsInherited(method)) return true;
        var declaring = method.DeclaringType;
        return declaring is { IsGenericType: true }
               && declaring.GetGenericTypeDefinition().FullName == "Koan.Canon.Web.Controllers.CanonEntitiesController`1";
    }

    private static bool TryMapOperation(string methodName, out EntityEndpointOperationKind kind)
    {
        switch (methodName)
        {
            case nameof(EntityReadController<IEntity>.GetCollection):
                kind = EntityEndpointOperationKind.Collection;
                return true;
            case nameof(EntityReadController<IEntity>.Query):
                kind = EntityEndpointOperationKind.Query;
                return true;
            case nameof(EntityReadController<IEntity>.GetNew):
                kind = EntityEndpointOperationKind.GetNew;
                return true;
            case nameof(EntityReadController<IEntity>.GetById):
                kind = EntityEndpointOperationKind.GetById;
                return true;
            case nameof(EntityWriteController<IEntity>.Upsert):
                kind = EntityEndpointOperationKind.Upsert;
                return true;
            case nameof(EntityBulkController<IEntity>.UpsertMany):
                kind = EntityEndpointOperationKind.UpsertMany;
                return true;
            case nameof(EntityWriteController<IEntity>.Delete):
                kind = EntityEndpointOperationKind.Delete;
                return true;
            case nameof(EntityBulkController<IEntity>.DeleteMany):
                kind = EntityEndpointOperationKind.DeleteMany;
                return true;
            case nameof(EntityBulkController<IEntity>.DeleteByQuery):
                kind = EntityEndpointOperationKind.DeleteByQuery;
                return true;
            case nameof(EntityBulkController<IEntity>.DeleteAll):
                kind = EntityEndpointOperationKind.DeleteAll;
                return true;
            case nameof(EntityWriteController<IEntity>.Patch):
                kind = EntityEndpointOperationKind.Patch;
                return true;
            default:
                kind = EntityEndpointOperationKind.None;
                return false;
        }
    }
}
