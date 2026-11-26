using Koan.Data.Abstractions;
using Koan.Web.Controllers;
using Koan.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace Koan.Web.Forms.Filters;

/// <summary>
/// Enables form content types (<c>application/x-www-form-urlencoded</c> and <c>multipart/form-data</c>) on declared
/// entity <c>Patch</c> overrides when <c>Sylin.Koan.Web.Forms</c> is referenced.
/// </summary>
internal sealed class FormPatchConsumesConvention : IControllerModelConvention
{
    public void Apply(ControllerModel controller)
    {
        if (!EntityOperation.IsDeclared(controller.ControllerType)) return;
        foreach (var action in controller.Actions)
        {
            if (!EntityOperation.IsEntityOperation(action.ActionMethod)) continue;
            if (EntityOperation.IsInherited(action.ActionMethod)) continue;
            if (action.ActionMethod.Name != nameof(EntityWriteController<IEntity>.Patch)) continue;

            var consumes = new ConsumesAttribute(
                KoanWebConstants.ContentTypes.ApplicationJsonPatch,
                KoanWebConstants.ContentTypes.ApplicationMergePatch,
                KoanWebConstants.ContentTypes.ApplicationJson,
                KoanWebConstants.ContentTypes.FormUrlEncoded,
                KoanWebConstants.ContentTypes.MultipartForm);

            for (var i = 0; i < action.Filters.Count; i++)
                if (action.Filters[i] is ConsumesAttribute) action.Filters[i] = consumes;

            foreach (var selector in action.Selectors)
            {
                for (var i = 0; i < selector.ActionConstraints.Count; i++)
                    if (selector.ActionConstraints[i] is ConsumesAttribute) selector.ActionConstraints[i] = consumes;
                for (var i = 0; i < selector.EndpointMetadata.Count; i++)
                    if (selector.EndpointMetadata[i] is ConsumesAttribute) selector.EndpointMetadata[i] = consumes;
            }
        }
    }
}
