using Koan.Web.Controllers;
using Koan.Web.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Koan.Web.Forms.Hosting;

/// <summary>
/// WEB-0088 — the method a page's form asks for. A browser's form can only <c>POST</c>, so a form that changes or deletes a row names
/// <c>PATCH</c> or <c>DELETE</c> in its <see cref="KoanWebConstants.Form.Method"/> field, and the request is routed as that method where a
/// declared entity controller's own change or delete takes that method at the address it was sent to.
/// </summary>
internal sealed class FormMethod
{
    private Compiled? _compiled;

    public static bool Served(IServiceProvider services)
    {
        if (services.GetService<ApplicationPartManager>() is not { } parts) return false;
        var controllers = new ControllerFeature();
        parts.PopulateFeature(controllers);
        return controllers.Controllers.Any(controller => EntityOperation.IsDeclared(controller) && EntityOperation.EntityOf(controller) is not null);
    }

    public async Task Override(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        if (HttpMethods.IsPost(request.Method) && MediaTypeHeaderValue.TryParse(request.ContentType, out var media)
            && media.MediaType.Equals(KoanWebConstants.ContentTypes.FormUrlEncoded, StringComparison.OrdinalIgnoreCase)
            && Reached(context) is { } reached)
        {
            Bound(context, reached);
            try
            {
                var asked = (await request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false))[KoanWebConstants.Form.Method].ToString();
                if ((HttpMethods.IsPatch(asked) || HttpMethods.IsDelete(asked)) && HttpMethods.GetCanonicalizedValue(asked) is var method
                    && reached.Any(endpoint => endpoint.Changes && endpoint.Methods.Contains(method, StringComparer.OrdinalIgnoreCase)))
                    request.Method = method;
            }
            catch (BadHttpRequestException tooLarge) when (tooLarge.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                await Answers.TooLarge().ExecuteResultAsync(new ActionContext(context, context.GetRouteData(), new ActionDescriptor())).ConfigureAwait(false);
                return;
            }
            catch (InvalidDataException)
            {
            }
        }

        await next(context).ConfigureAwait(false);
    }

    private List<Reach>? Reached(HttpContext context)
    {
        var path = context.Request.Path;
        List<Reach>? reached = null;
        var changes = false;
        foreach (var endpoint in Plan(context))
        {
            if (!endpoint.Matcher.TryMatch(path, new RouteValueDictionary())) continue;
            (reached ??= []).Add(endpoint);
            changes |= endpoint.Changes;
        }
        return changes ? reached : null;
    }

    private static void Bound(HttpContext context, List<Reach> reached)
    {
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } body)
        {
            var server = body.MaxRequestBodySize;
            long? least = null;
            for (var i = 0; i < reached.Count; i++)
            {
                var own = reached[i].Endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>() is { } limit ? limit.MaxRequestBodySize : server;
                least = i == 0 ? own : least is null ? own : own is null ? least : Math.Min(least.Value, own.Value);
            }
            body.MaxRequestBodySize = least;
        }

        var forms = reached.Select(endpoint => endpoint.Endpoint.Metadata.GetMetadata<IFormOptionsMetadata>()).OfType<IFormOptionsMetadata>().ToArray();
        if (forms.Length == 0 || context.Features.Get<IFormFeature>()?.Form is not null) return;
        var host = context.RequestServices.GetService<IOptions<FormOptions>>()?.Value ?? new FormOptions();
        context.Features.Set<IFormFeature>(new FormFeature(context.Request, new FormOptions
        {
            BufferBody = host.BufferBody,
            MemoryBufferThreshold = host.MemoryBufferThreshold,
            BufferBodyLengthLimit = host.BufferBodyLengthLimit,
            ValueCountLimit = forms.Select(form => form.ValueCountLimit).Aggregate(host.ValueCountLimit, Least),
            KeyLengthLimit = forms.Select(form => form.KeyLengthLimit).Aggregate(host.KeyLengthLimit, Least),
            ValueLengthLimit = forms.Select(form => form.ValueLengthLimit).Aggregate(host.ValueLengthLimit, Least),
        }));
    }

    private static int Least(int limit, int? own) => own is { } stated ? Math.Min(limit, stated) : limit;

    private Reach[] Plan(HttpContext context)
    {
        var endpoints = context.RequestServices.GetRequiredService<EndpointDataSource>().Endpoints;
        if (_compiled is { } compiled && ReferenceEquals(compiled.From, endpoints)) return compiled.Reaches;
        var reaches = new List<Reach>();
        foreach (var endpoint in endpoints)
        {
            if (endpoint is not RouteEndpoint route) continue;
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
            var changes = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action
                          && EntityOperation.IsDeclared(action.ControllerTypeInfo) && EntityOperation.IsEntityOperation(action.MethodInfo)
                          && methods?.Any(method => HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method)) == true;
            if (!changes && methods is not null && !methods.Any(HttpMethods.IsPost)) continue;
            reaches.Add(new Reach(new TemplateMatcher(new RouteTemplate(route.RoutePattern), new RouteValueDictionary(route.RoutePattern.Defaults)),
                endpoint, changes, methods ?? []));
        }
        var built = reaches.ToArray();
        _compiled = new Compiled(endpoints, built);
        return built;
    }

    private sealed record Reach(TemplateMatcher Matcher, Endpoint Endpoint, bool Changes, IReadOnlyList<string> Methods);

    private sealed record Compiled(IReadOnlyList<Endpoint> From, Reach[] Reaches);
}
