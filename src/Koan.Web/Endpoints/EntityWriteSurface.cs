using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace Koan.Web.Endpoints;

/// <summary>
/// Which MVC actions write an Entity, and whether its storage policy refuses them (DATA-0183).
/// The one predicate the 405 filter, OpenAPI and <c>client.mjs</c> share.
/// </summary>
public static class EntityWriteSurface
{
    private static readonly ConcurrentDictionary<ActionDescriptor, Type?> Cache = new();

    private static readonly HashSet<string> WriteMethodNames = new(StringComparer.Ordinal)
    {
        nameof(EntityWriteController<IEntity>.Upsert),
        nameof(EntityWriteController<IEntity>.Put),
        nameof(EntityWriteController<IEntity>.Delete),
        nameof(EntityWriteController<IEntity>.Patch),
        nameof(EntityWriteController<IEntity>.ExecuteStateTransition),
        nameof(EntityBulkController<IEntity>.UpsertMany),
        nameof(EntityBulkController<IEntity>.DeleteMany),
        nameof(EntityBulkController<IEntity>.DeleteByQuery),
        nameof(EntityBulkController<IEntity>.DeleteAll),
    };

    /// <summary>The Entity an inherited entity write action or a projected transition writes; otherwise null.</summary>
    /// <param name="action">The MVC action descriptor to inspect.</param>
    public static Type? WrittenEntity(ActionDescriptor action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return Cache.GetOrAdd(action, static descriptor => ResolveWrittenEntity(descriptor));
    }

    /// <summary>True when <see cref="WrittenEntity"/> is non-null and <see cref="EntityStoragePolicies.For"/> reports <c>ReadOnly</c>.</summary>
    /// <param name="action">The MVC action descriptor to inspect.</param>
    public static bool IsRefused(ActionDescriptor action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return WrittenEntity(action) is { } entity && EntityStoragePolicies.For(entity).ReadOnly;
    }

    private static Type? ResolveWrittenEntity(ActionDescriptor action)
    {
        if (action is not ControllerActionDescriptor controllerAction)
        {
            return null;
        }

        var controllerType = controllerAction.ControllerTypeInfo.AsType();
        if (EntityOperation.EntityOf(controllerType) is not { } entityType)
        {
            return null;
        }

        if (controllerAction.Properties.ContainsKey(EntityStateTransitionConvention.VerbPropertyKey))
        {
            return entityType;
        }

        var baseMethod = controllerAction.MethodInfo.GetBaseDefinition();
        var declaringType = baseMethod.DeclaringType;
        if (declaringType is not { IsGenericType: true })
        {
            return null;
        }

        var genericDef = declaringType.GetGenericTypeDefinition();
        if ((genericDef == typeof(EntityWriteController<>) || genericDef == typeof(EntityBulkController<>))
            && WriteMethodNames.Contains(baseMethod.Name))
        {
            return entityType;
        }

        return null;
    }
}
