using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace Koan.Web.Attributes;

/// <summary>
/// Suppresses all non-overridden inherited actions on an entity controller without enabling
/// <see cref="DeclaredAttribute"/>'s implicit keyset paging, write-set enforcement, query-word stripping,
/// or PRG semantics. Use when only route subsetting is desired.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class ExplicitEndpointsAttribute : Attribute, IControllerModelConvention
{
    void IControllerModelConvention.Apply(ControllerModel controller)
    {
        foreach (var action in controller.Actions.ToArray())
        {
            if (!EntityOperation.IsEntityOperation(action.ActionMethod)) continue;
            if (EntityOperation.IsInherited(action.ActionMethod))
            {
                controller.Actions.Remove(action);
                continue;
            }

            DeclaredAttribute.OwnRoute(action);
        }
    }
}
