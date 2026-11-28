using System;
using Koan.Web.Admin.Contracts;
using Koan.Web.Admin.Options;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.Options;

namespace Koan.Web.Admin.Infrastructure;

internal sealed class KoanAdminRouteConvention : IApplicationModelConvention
{
    public const string RootPlaceholder = "[koan-admin-root]";
    public const string StudioPlaceholder = "[koan-studio-root]";

    private readonly KoanAdminRouteMap _routes;
    private readonly string _studioRoute;

    public KoanAdminRouteConvention(IOptions<KoanAdminOptions> options)
    {
        _routes = KoanAdminPathUtility.BuildMap(options.Value.PathPrefix);
        _studioRoute = KoanAdminPathUtility.NormalizeStudioRoute(options.Value.StudioRoute);
    }

    public void Apply(ApplicationModel application)
    {
        var map = _routes;
        var studioRoute = _studioRoute;
        foreach (var controller in application.Controllers)
        {
            foreach (var selector in controller.Selectors)
            {
                if (selector.AttributeRouteModel is { Template: { } template })
                {
                    var updated = Replace(template, map, studioRoute);
                    if (!string.Equals(updated, template, StringComparison.Ordinal))
                    {
                        selector.AttributeRouteModel.Template = updated;
                    }
                }
            }

            foreach (var action in controller.Actions)
            {
                foreach (var selector in action.Selectors)
                {
                    if (selector.AttributeRouteModel is { Template: { } template })
                    {
                        var updated = Replace(template, map, studioRoute);
                        if (!string.Equals(updated, template, StringComparison.Ordinal))
                        {
                            selector.AttributeRouteModel.Template = updated;
                        }
                    }
                }
            }
        }
    }

    private static string Replace(string template, KoanAdminRouteMap map, string studioRoute)
    {
        var updated = template;
        if (updated.Contains(RootPlaceholder, StringComparison.Ordinal))
        {
            updated = updated.Replace(RootPlaceholder, map.RootTemplate, StringComparison.Ordinal);
        }
        if (updated.Contains(StudioPlaceholder, StringComparison.Ordinal))
        {
            updated = updated.Replace(StudioPlaceholder, studioRoute, StringComparison.Ordinal);
        }
        return updated;
    }
}
