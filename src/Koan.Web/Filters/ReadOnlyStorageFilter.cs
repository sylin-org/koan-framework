using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Koan.Web.Filters;

/// <summary>
/// DATA-0183 (trap 4, RO3): global resource filter that refuses inherited entity write actions and projected state
/// transitions on read-only Entities with <c>405 Method Not Allowed</c>, <c>Allow: GET, HEAD</c>, and
/// <see cref="StoragePolicyCodes.ReadOnlyRefused"/> before body binding. Evaluates the Entity's coarse
/// <see cref="IAuthorize"/> gate first so <c>401</c>/<c>403</c> keep precedence over <c>405</c>.
/// </summary>
internal sealed class ReadOnlyStorageFilter : IAsyncResourceFilter
{
    public static readonly ReadOnlyStorageFilter Instance = new();

    private const string AllowedMethods = "GET, HEAD";

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        if (EntityWriteSurface.WrittenEntity(context.ActionDescriptor) is { } entity
            && EntityStoragePolicies.For(entity).ReadOnly)
        {
            var http = context.HttpContext;
            if (http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Failure is not null)
            {
                context.Result = Answers.Denied(http, AuthorizeDecision.Challenged());
                return;
            }

            var origins = http.RequestServices.GetService<IOptions<OriginOptions>>()?.Value ?? OriginOptions.Empty;
            var user = OriginStamp.Apply(http.User, OriginResolver.FromHttpContext(http, origins));
            var authorize = http.RequestServices.GetService<IAuthorize>();
            var action = EntityAuthorization.ActionOf(http.Request.Method);
            if (await EntityAuthorization.Decide(authorize, user, action, entity, http.RequestAborted).ConfigureAwait(false) is { } denied)
            {
                context.Result = Answers.Denied(http, denied);
                return;
            }

            http.Response.Headers[HeaderNames.Allow] = AllowedMethods;
            var detail = $"{entity.Name} is read-only on this route; {http.Request.Method} is not allowed. Read it with GET.";
            context.Result = new Problem(
                StatusCodes.Status405MethodNotAllowed,
                detail,
                StoragePolicyCodes.ReadOnlyRefused).ToResult();
            return;
        }

        await next().ConfigureAwait(false);
    }

    internal sealed class Registration : IConfigureOptions<MvcOptions>
    {
        public void Configure(MvcOptions options) => options.Filters.Add(Instance);
    }
}
