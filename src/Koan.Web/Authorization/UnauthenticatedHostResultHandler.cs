using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Koan.Web.Authorization;

/// <summary>
/// An authorization requirement the caller does not meet is answered by ASP.NET through the authentication scheme that
/// challenges (401) or forbids (403). A host that registered no such scheme has none to ask, and the standard handler
/// throws "No authenticationScheme was specified" (HTTP 500) for an anonymous caller of a bare <c>[Authorize]</c> route.
/// This handler answers that case itself, 401 for a challenge and 403 for a forbid, and hands everything else to the
/// standard handler unchanged: a host that registered a scheme, or a policy that names its own schemes, behaves as before.
/// </summary>
internal sealed class UnauthenticatedHostResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _standard = new();

    public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
    {
        if (policy.AuthenticationSchemes.Count == 0 && !authorizeResult.Succeeded)
        {
            var schemes = context.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>();
            if (authorizeResult.Challenged && await schemes.GetDefaultChallengeSchemeAsync().ConfigureAwait(false) is null)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                if (!context.Response.Headers.ContainsKey(HeaderNames.WWWAuthenticate))
                    foreach (var challenge in context.RequestServices.GetServices<IChallenge>())
                        context.Response.Headers.Append(HeaderNames.WWWAuthenticate, challenge.For(context));
                return;
            }
            if (authorizeResult.Forbidden && await schemes.GetDefaultForbidSchemeAsync().ConfigureAwait(false) is null)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
        }
        await _standard.HandleAsync(next, context, policy, authorizeResult).ConfigureAwait(false);
    }
}
