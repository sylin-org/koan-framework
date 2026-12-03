using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Koan.Core;
using Koan.Core.Nodes;
using Koan.Web.Auth.Domain;
using Koan.Web.Auth.Extensions;
using Koan.Web.Auth.Infrastructure;
using Koan.Web.Auth.Options;
using Koan.Web.Auth.Providers;

namespace Koan.Web.Auth.Hosting;

/// <summary>
/// WEB-0071 — registers a maintained ASP.NET <see cref="OAuthHandler{TOptions}"/> /
/// <see cref="OpenIdConnectHandler"/> scheme per effective provider at startup (post-build, full DI),
/// so id_token validation, nonce, PKCE, state, and correlation are owned by the framework rather than
/// hand-rolled. The provider set is compiled once by <see cref="AuthProviderPlan"/> from connector definitions and
/// configuration; each eligible provider's node seeds its own scheme here (<see cref="ProviderScheme"/>), with the
/// client secret its credential holds.
/// </summary>
/// <remarks>
/// CRITICAL: <see cref="IOptionsMonitorCache{TOptions}.TryAdd"/> caches the instance verbatim and bypasses
/// the configure/post-configure pipeline, so we run the matching <c>*PostConfigureOptions.PostConfigure</c>
/// MANUALLY before seeding — otherwise <c>StateDataFormat</c>/<c>DataProtectionProvider</c>/<c>Backchannel</c>
/// stay null and the handler NPEs at challenge. The three application-policy controls the maintained handler
/// does not own (claim mapping, external-identity link, return-url allow-list) are ported into the handler
/// events here / the challenge entry-point.
/// </remarks>
internal static class AuthSchemeSeeder
{
    private const string ExtraClaimPermission = "Koan.permission";

    /// <summary>
    /// Seeds the scheme of one OIDC or OAuth2 provider (<paramref name="route"/>) from its node: the client secret is the
    /// node's credential and the back-channel is the node's bound client (<see cref="ProviderHttp"/>), or, for a
    /// self-hosted provider, <see cref="SelfHostedBackchannelHandler"/>. Another protocol's scheme is its connector's;
    /// nothing is seeded for it.
    /// </summary>
    public static void Seed(AuthProviderRoute route, AdapterNode node, IServiceProvider sp)
    {
        var clientSecret = node.Credential?.Reveal();
        var schemes = sp.GetRequiredService<IAuthenticationSchemeProvider>();
        var dp = sp.GetRequiredService<IDataProtectionProvider>();
        var log = sp.GetService<ILoggerFactory>()?.CreateLogger("Koan.Web.Auth.AuthSchemeSeeder");

        var id = route.Id;
        var cfg = route.Options;
        var type = route.Info.Protocol;
        if (type == AuthProviderProtocols.OAuth2)
        {
            var opts = BuildOAuthOptions(id, cfg, clientSecret, Backchannel(route, node, sp));
            new OAuthPostConfigureOptions<OAuthOptions, OAuthHandler<OAuthOptions>>(dp).PostConfigure(id, opts);   // MUST precede TryAdd (see remarks)
            // A relative endpoint is addressed against the placeholder, which the self-hosted back-channel sends to the bound address.
            if (route.SelfHosted) opts.Backchannel.BaseAddress = SelfHostedBackchannelHandler.PlaceholderBaseUri;
            sp.GetRequiredService<IOptionsMonitorCache<OAuthOptions>>().TryAdd(id, opts);
            schemes.AddScheme(new AuthenticationScheme(id, cfg.DisplayName ?? id, typeof(OAuthHandler<OAuthOptions>)));
        }
        else if (type == AuthProviderProtocols.Oidc)
        {
            var opts = BuildOidcOptions(id, cfg, clientSecret, Backchannel(route, node, sp), sp);
            new OpenIdConnectPostConfigureOptions(dp).PostConfigure(id, opts);    // MUST precede TryAdd (see remarks)
            sp.GetRequiredService<IOptionsMonitorCache<OpenIdConnectOptions>>().TryAdd(id, opts);
            schemes.AddScheme(new AuthenticationScheme(id, cfg.DisplayName ?? id, typeof(OpenIdConnectHandler)));
        }
        else return;

        log?.LogDebug("Koan.Web.Auth: seeded {Type} scheme for provider {Provider}", type, id);
    }

    /// <summary>The issuer rules registered for provider <paramref name="id"/>; a provider takes one (<see cref="IIssuerRule"/>).</summary>
    public static IIssuerRule[] IssuerRules(string id, IServiceProvider sp)
        => sp.GetServices<IIssuerRule>().Where(rule => string.Equals(rule.ProviderId, id, StringComparison.OrdinalIgnoreCase)).ToArray();

    /// <summary>Removes the scheme and the options seeded for provider <paramref name="id"/>, before it is seeded again.</summary>
    public static void Forget(string id, IServiceProvider sp)
    {
        sp.GetRequiredService<IAuthenticationSchemeProvider>().RemoveScheme(id);
        sp.GetRequiredService<IOptionsMonitorCache<OAuthOptions>>().TryRemove(id);
        sp.GetRequiredService<IOptionsMonitorCache<OpenIdConnectOptions>>().TryRemove(id);
    }

    /// <summary>
    /// What an OIDC authority served over plain http is: discovery, keys and tokens the network can read and alter. A
    /// <see cref="KoanMagic"/>, refused in Production unless the host accepts the class of risk. A self-hosted (relative)
    /// authority is the application itself, and is not this.
    /// </summary>
    public static readonly KoanMagic HttpAuthority = new(
        Capability: "an OIDC provider whose authority is plain http",
        Risk: "its discovery document, signing keys and tokens cross the network unencrypted, so anyone on the path can read or replace them.",
        Remedy: "configure the provider's Authority as an https URL");

    // The handler the maintained scheme sends its back-channel through: the node's bound client, or, for a self-hosted
    // provider (no route on its node), the handler that reads the bound address at use.
    private static HttpMessageHandler Backchannel(AuthProviderRoute route, AdapterNode node, IServiceProvider sp)
        => route.SelfHosted
            ? new SelfHostedBackchannelHandler(route.Http, sp, sp.GetService<TimeProvider>() ?? TimeProvider.System)
            : node.Http?.Handler() ?? throw new InvalidOperationException($"Node '{node.Id}' has no bound back-channel client.");

    private static OAuthOptions BuildOAuthOptions(string id, ProviderOptions cfg, string? clientSecret, HttpMessageHandler backchannel)
    {
        var o = new OAuthOptions
        {
            // Browser-facing: relative is fine (the redirect below roots it at the request's path base). A relative
            // server-facing endpoint stays relative: the self-hosted back-channel addresses it at use.
            AuthorizationEndpoint = cfg.AuthorizationEndpoint ?? "",
            TokenEndpoint = cfg.TokenEndpoint ?? "",
            UserInformationEndpoint = cfg.UserInfoEndpoint ?? "",
            ClientId = cfg.ClientId ?? "",
            ClientSecret = clientSecret ?? "",
            UsePkce = true, // parity gap: the hand-rolled OAuth2 path shipped NO PKCE
        };
        o.BackchannelHttpHandler = backchannel;
        if (cfg.Scopes is { Length: > 0 })
        {
            o.Scope.Clear();
            foreach (var s in cfg.Scopes) o.Scope.Add(s);
        }
        o.Events = new OAuthEvents
        {
            OnRedirectToAuthorizationEndpoint = ctx =>
            {
                var url = ReturnUrlPolicy.UnderPathBase(ctx.RedirectUri, ctx.HttpContext.Request.PathBase);
                if (ctx.Properties.Items.TryGetValue("prompt", out var prompt) && !string.IsNullOrWhiteSpace(prompt))
                    url = Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(url, "prompt", prompt!);
                ctx.Response.Redirect(url);
                return Task.CompletedTask;
            },
            OnCreatingTicket = async ctx =>
            {
                var json = "{}";
                var user = new JsonObject();
                if (!string.IsNullOrEmpty(ctx.Options.UserInformationEndpoint))
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, ctx.Options.UserInformationEndpoint);
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ctx.AccessToken);
                    using var resp = await ctx.Backchannel.SendAsync(req, ctx.HttpContext.RequestAborted);
                    resp.EnsureSuccessStatusCode();
                    json = await resp.Content.ReadAsStringAsync(ctx.HttpContext.RequestAborted);
                    user = JsonNode.Parse(json) as JsonObject ?? new JsonObject();
                }
                ApplyClaims(ctx.Identity!, user, cfg);
                await LoginArrival.Arrive(ctx.HttpContext, ctx.Properties, Login(ctx.Scheme.Name, user, json));
            },
            OnAccessDenied = ctx =>
            {
                if (SignInFailureReturn.Redirect(ctx.HttpContext, ctx.Properties, SignInFailure.AccessDenied)) ctx.HandleResponse();
                return Task.CompletedTask;
            }
        };
        RemoteScheme.Configure(id, o);
        return o;
    }

    private static OpenIdConnectOptions BuildOidcOptions(string id, ProviderOptions cfg, string? clientSecret, HttpMessageHandler backchannel, IServiceProvider sp)
    {
        // A RELATIVE authority (the self-hosted Test IdP's /.testoauth, served by this same app) is resolved
        // per-request from the live host via RequestHostOidcConfigurationManager (boot-time ASPNETCORE_URLS is
        // unreliable, and the discovery doc's browser-facing endpoints must carry the public host). Real providers
        // ship an absolute authority used directly.
        var selfHosted = ProviderHttp.Relative(cfg.Authority);
        var authority = selfHosted ? "" : cfg.Authority ?? "";
        var o = new OpenIdConnectOptions
        {
            Authority = authority,
            // http metadata only for a self-hosted authority, or an http authority the host's gate allows.
            RequireHttpsMetadata = !selfHosted && !AllowsHttpAuthority(id, authority, sp),
            BackchannelHttpHandler = backchannel,
            ClientId = cfg.ClientId ?? "",
            ClientSecret = clientSecret,
            ResponseType = "code",
            // Align with the GET authorization-response redirect (the dev Test IdP doesn't form_post).
            ResponseMode = "query",
            UsePkce = true,
            GetClaimsFromUserInfoEndpoint = true, // roles/perms/extras come from userinfo (UserInfoMapper)
        };
        // WEB-0071: the nonce cookie follows the correlation cookie's policy (RemoteScheme): the application root, and
        // the front-channel request's scheme.
        o.NonceCookie = RequestSchemeAdaptiveCookieBuilder.Wrap(o.NonceCookie);
        if (selfHosted)
        {
            var http = sp.GetService<IHttpContextAccessor>()
                ?? throw new InvalidOperationException(
                    "Koan.Web.Auth: a self-hosted OIDC provider (relative authority) requires IHttpContextAccessor; " +
                    "ensure services.AddHttpContextAccessor() is registered.");
            o.ConfigurationManager = new RequestHostOidcConfigurationManager(
                cfg.Authority!,
                http,
                o,
                sp.GetRequiredService<Koan.Web.Hosting.KoanWebBaseUrl>(),
                sp.GetService<TimeProvider>());
        }
        if (cfg.Scopes is { Length: > 0 })
        {
            o.Scope.Clear();
            foreach (var s in cfg.Scopes) o.Scope.Add(s);
        }
        else
        {
            o.Scope.Clear();
            o.Scope.Add("openid");
            o.Scope.Add("profile");
            o.Scope.Add("email");
        }
        o.Events = new OpenIdConnectEvents
        {
            OnRedirectToIdentityProvider = ctx =>
            {
                if (ctx.Properties.Items.TryGetValue("prompt", out var prompt) && !string.IsNullOrWhiteSpace(prompt))
                    ctx.ProtocolMessage.Prompt = prompt;
                return Task.CompletedTask;
            },
            // id_token signature/issuer/audience/nonce/expiry are validated by the handler before this fires.
            OnUserInformationReceived = async ctx =>
            {
                if (ctx.Principal?.Identity is not ClaimsIdentity identity) return;
                var json = ctx.User.RootElement.GetRawText();
                var user = JsonNode.Parse(json) as JsonObject ?? new JsonObject();
                ApplyClaims(identity, user, cfg);
                await LoginArrival.Arrive(ctx.HttpContext, ctx.Properties, Login(ctx.Scheme.Name, user, json));
            },
            OnAccessDenied = ctx =>
            {
                if (SignInFailureReturn.Redirect(ctx.HttpContext, ctx.Properties, SignInFailure.AccessDenied)) ctx.HandleResponse();
                return Task.CompletedTask;
            }
        };
        RemoteScheme.Configure(id, o);
        // The issuer validator is the layer's: the provider's one rule answers it, or the standard check stays.
        if (IssuerRules(id, sp) is [var rule]) o.TokenValidationParameters.IssuerValidator = rule.For(cfg);
        return o;
    }

    /// <summary>
    /// The sub/name/avatar mapping every provider gets, whether it verified its email, and, only where the provider opts
    /// in, its roles, permissions and extra claims (<see cref="UserInfoMapper"/>). An extra claim never takes a type Koan
    /// reads as its own (<c>koan*</c>); <see cref="ProviderClaimPolicy"/> then strips reserved roles at the cookie.
    /// Fail-closed: a missing identifier does NOT mint a synthetic "user" id (that collapsed anonymous logins).
    /// </summary>
    private static void ApplyClaims(ClaimsIdentity identity, JsonObject user, ProviderOptions cfg)
    {
        var sub = GetString(user, "sub") ?? GetString(user, "id");
        var name = GetString(user, "name") ?? GetString(user, "username");
        var avatar = GetString(user, "avatar") ?? GetString(user, "picture");

        if (string.IsNullOrWhiteSpace(sub))
        {
            throw new InvalidOperationException(
                "Koan Web Auth rejected the external identity because userinfo contained neither 'sub' nor 'id'.");
        }

        ProviderLogin.Claim(identity, sub, name, avatar);

        // Userinfo is the provider's latest word on its email, and id_token claims arrived before it.
        if (user.TryGetPropertyValue(SignInProof.EmailVerifiedClaim, out var verifiedNode) && verifiedNode is JsonValue verified)
        {
            foreach (var stale in identity.FindAll(SignInProof.EmailVerifiedClaim).ToArray()) identity.TryRemoveClaim(stale);
            if ((verified.TryGetValue<bool>(out var b) && b)
                || (verified.TryGetValue<string>(out var s) && string.Equals(s, "true", StringComparison.OrdinalIgnoreCase)))
                identity.AddClaim(new Claim(SignInProof.EmailVerifiedClaim, "true"));
        }

        if (cfg.MapRolesAndClaims != true) return;
        var (roles, perms, extras) = UserInfoMapper.Map(user);
        foreach (var r in roles)
            if (!identity.HasClaim(ClaimTypes.Role, r)) identity.AddClaim(new Claim(ClaimTypes.Role, r));
        foreach (var p in perms)
            if (!identity.HasClaim(ExtraClaimPermission, p)) identity.AddClaim(new Claim(ExtraClaimPermission, p));
        foreach (var kv in extras)
            if (!kv.Key.StartsWith("koan", StringComparison.OrdinalIgnoreCase) && !identity.HasClaim(kv.Key, kv.Value))
                identity.AddClaim(new Claim(kv.Key, kv.Value));
    }

    /// <summary>The login a provider's userinfo vouches for. Fail-closed: userinfo with no identifier signs no one in.</summary>
    private static ExternalIdentity Login(string provider, JsonObject user, string claimsJson)
    {
        var sub = GetString(user, "sub") ?? GetString(user, "id");
        if (string.IsNullOrWhiteSpace(sub))
        {
            throw new InvalidOperationException(
                $"Koan Web Auth rejected provider '{provider}' because userinfo contained neither 'sub' nor 'id'.");
        }

        return ProviderLogin.Identity(provider, sub, claimsJson);
    }

    private static string? GetString(JsonObject obj, string key)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null) return null;
        return node is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : node.ToString();
    }

    // An http authority is the HttpAuthority magic: allowed outside Production, refused there unless the host accepts it.
    private static bool AllowsHttpAuthority(string id, string authority, IServiceProvider sp)
    {
        if (!authority.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return false;
        var allow = sp.GetService<IConfiguration>()?.GetValue<bool?>(Koan.Core.Infrastructure.Constants.Configuration.Koan.AllowMagicInProduction);
        var verdict = KoanEnv.Gate.Evaluate(HttpAuthority, sp.GetService<Microsoft.Extensions.Hosting.IHostEnvironment>(), allow);
        if (verdict != MagicVerdict.Refused) return true;
        throw new InvalidOperationException(
            $"Koan refuses {HttpAuthority.Capability} ('{id}') in Production. {HttpAuthority.Risk} To allow it: {HttpAuthority.Remedy}, " +
            $"or set {Koan.Core.Infrastructure.Constants.Configuration.Koan.AllowMagicInProduction}=true to accept this class of risk framework-wide.");
    }
}
