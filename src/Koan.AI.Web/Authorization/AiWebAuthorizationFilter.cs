using Koan.AI.Web.Options;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.AI.Web.Authorization;

/// <summary>
/// Enforces authentication, authorization policies, and Production model-management gating on <see cref="Controllers.AiController"/>.
/// </summary>
internal sealed class AiWebAuthorizationFilter(
    IOptions<AiWebOptions> options,
    KoanEnvironment environment) : IAsyncAuthorizationFilter
{
    private static readonly KoanMagic AnonymousAccessMagic = new(
        Capability: "anonymous AI HTTP access",
        Risk: "unauthenticated callers can invoke AI inference, embeddings, OCR, and adapter inventory",
        Remedy: "authenticate callers or set Koan:AI:Web:AllowAnonymousInProduction=true");

    private static readonly KoanMagic ModelManagementMagic = new(
        Capability: "AI model management endpoints",
        Risk: "unrestricted model install, refresh, and flush operations can alter runtime model state and exhaust host storage or bandwidth",
        Remedy: "set Koan:AI:Web:EnableModelManagement=true and authenticate callers");

    private readonly IOptions<AiWebOptions> _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly KoanEnvironment _environment = environment ?? throw new ArgumentNullException(nameof(environment));

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
        {
            return;
        }

        var opts = _options.Value;
        var posture = _environment.Snapshot;
        var isModelManagement = context.ActionDescriptor.EndpointMetadata.OfType<AiModelManagementAttribute>().Any();

        if (isModelManagement
            && (opts.EnableModelManagement == false
                || !KoanEnv.Gate.Allows(ModelManagementMagic with { Consent = opts.EnableModelManagement == true }, posture)))
        {
            context.Result = new Problem(
                StatusCodes.Status403Forbidden,
                "AI model management is disabled in this environment.").ToResult();
            return;
        }

        var allowsAnonymous = KoanEnv.Gate.Allows(
            AnonymousAccessMagic with { Consent = opts.AllowAnonymousInProduction },
            posture);
        var requireAuth = opts.RequireAuthentication ?? !allowsAnonymous;
        var modelManagementRequiresAuth = isModelManagement
            && !KoanEnv.Gate.Allows(AnonymousAccessMagic with { Consent = false }, posture);

        var http = context.HttpContext;
        var isAuthenticated = http.User?.Identity?.IsAuthenticated == true;
        var authRejected = http.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult?.Failure is not null;

        if ((requireAuth || modelManagementRequiresAuth) && (!isAuthenticated || authRejected))
        {
            context.Result = await ChallengeOrProblem(http).ConfigureAwait(false);
            return;
        }

        if (!string.IsNullOrWhiteSpace(opts.Policy))
        {
            var denied = await EnforcePolicy(http, opts.Policy, isAuthenticated && !authRejected).ConfigureAwait(false);
            if (denied is not null)
            {
                context.Result = denied;
                return;
            }
        }

        if (isModelManagement && !string.IsNullOrWhiteSpace(opts.ModelManagementPolicy))
        {
            var denied = await EnforcePolicy(http, opts.ModelManagementPolicy, isAuthenticated && !authRejected).ConfigureAwait(false);
            if (denied is not null)
            {
                context.Result = denied;
            }
        }
    }

    private static async Task<IActionResult> ChallengeOrProblem(HttpContext http)
    {
        var schemeProvider = http.RequestServices.GetService<IAuthenticationSchemeProvider>();
        var defaultChallenge = schemeProvider is not null
            ? await schemeProvider.GetDefaultChallengeSchemeAsync().ConfigureAwait(false)
            : null;

        return defaultChallenge is not null
            ? new ChallengeResult()
            : new Problem(StatusCodes.Status401Unauthorized, "Authentication is required to access AI endpoints.").ToResult();
    }

    private static async Task<IActionResult?> EnforcePolicy(HttpContext http, string policy, bool isAuthenticated)
    {
        var authService = http.RequestServices.GetService<IAuthorizationService>();
        if (authService is null)
        {
            return new Problem(StatusCodes.Status403Forbidden, "Authorization service is unavailable.").ToResult();
        }

        var result = await authService.AuthorizeAsync(http.User, resource: null, policy).ConfigureAwait(false);
        if (result.Succeeded)
        {
            return null;
        }

        if (!isAuthenticated)
        {
            return await ChallengeOrProblem(http).ConfigureAwait(false);
        }

        var schemeProvider = http.RequestServices.GetService<IAuthenticationSchemeProvider>();
        var defaultForbid = schemeProvider is not null
            ? await schemeProvider.GetDefaultForbidSchemeAsync().ConfigureAwait(false)
            : null;

        return defaultForbid is not null
            ? new ForbidResult()
            : new Problem(StatusCodes.Status403Forbidden, "You are not authorized to access this AI endpoint.").ToResult();
    }
}
