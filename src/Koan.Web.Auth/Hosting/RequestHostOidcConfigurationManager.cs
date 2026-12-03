using System;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core.Concurrency;
using Koan.Web.Hosting;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Koan.Web.Auth.Hosting;

/// <summary>
/// WEB-0071 — OIDC configuration manager for a SELF-HOSTED dev provider whose authority is RELATIVE (the Test IdP's
/// <c>/.testoauth</c>, served by this same app). The maintained handler fetches discovery server-side at the start of
/// the very first challenge. The live request owns the browser-facing issuer and authorization endpoint; the app's
/// bound server address owns discovery, token, userinfo, and JWKS traffic, which the scheme's back-channel
/// (<see cref="SelfHostedBackchannelHandler"/>, the one reader of that address) sends there at use. Keeping those two
/// addresses distinct is what makes the simulator work behind a proxy or in a container, where the browser's
/// <c>localhost</c> or public DNS name is not necessarily reachable from the application process. The public issuer is the application's base
/// URL (<see cref="KoanWebBaseUrl"/>, WEB-0078: <c>Koan:Web:ApplicationUrl</c> when set, else the URL the application
/// accepted (WEB-0081), else the request's scheme, host and path base), read per challenge; the back-channel adds the
/// request's path base, so discovery reaches the provider under the path Koan serves. Discovery documents are held in
/// one <see cref="BoundedMemo{TKey, TValue}"/> per path base, for <see cref="DocumentLifetime"/>; a refresh the handler
/// asks for (a key it does not know) forgets the current one.
/// </summary>
internal sealed class RequestHostOidcConfigurationManager : IConfigurationManager<OpenIdConnectConfiguration>
{
    private readonly string _relativeAuthority;
    private readonly IHttpContextAccessor _http;
    private readonly OpenIdConnectOptions _options;
    private readonly KoanWebBaseUrl _baseUrl;
    private readonly BoundedMemo<string, OpenIdConnectConfiguration> _documents;

    /// <summary>How long a discovered document is served before it is fetched again.</summary>
    internal static readonly TimeSpan DocumentLifetime = TimeSpan.FromMinutes(10);

    // One application serves few path bases.
    private const int MaxAddresses = 8;

    public RequestHostOidcConfigurationManager(
        string relativeAuthority,
        IHttpContextAccessor http,
        OpenIdConnectOptions options,
        KoanWebBaseUrl baseUrl,
        TimeProvider? time = null)
    {
        _relativeAuthority = "/" + relativeAuthority.Trim('/');
        _http = http;
        _options = options;
        _baseUrl = baseUrl ?? throw new ArgumentNullException(nameof(baseUrl));
        _documents = new BoundedMemo<string, OpenIdConnectConfiguration>(MaxAddresses, expireAfter: DocumentLifetime,
            comparer: StringComparer.Ordinal, time: time);
    }

    public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel)
    {
        var request = CurrentRequest();
        var publicBase = ResolvePublicBase(request);
        var pathBase = request.PathBase;
        var discovered = await _documents.Get(pathBase.Value ?? "", Fetch, cancel).ConfigureAwait(false);
        return Project(discovered, publicBase, pathBase);
    }

    public void RequestRefresh()
    {
        if (_http.HttpContext?.Request is not { } request) return;
        _documents.Forget(request.PathBase.Value ?? "");
    }

    // Addressed to the placeholder: the back-channel sends it to the bound address under the request's path base
    // (WEB-0078), because Koan serves nothing outside it.
    private ValueTask<OpenIdConnectConfiguration> Fetch(string pathBase, CancellationToken ct)
        => new(OpenIdConnectConfigurationRetriever.GetAsync(
            $"{SelfHostedBackchannelHandler.PlaceholderBaseUri.AbsoluteUri.TrimEnd('/')}{_relativeAuthority}/.well-known/openid-configuration",
            new HttpDocumentRetriever(_options.Backchannel) { RequireHttps = _options.RequireHttpsMetadata }, ct));

    private HttpRequest CurrentRequest()
        => _http.HttpContext?.Request
            ?? throw new InvalidOperationException(
                "Koan.Web.Auth: the self-hosted OIDC provider's authority is relative and there is no active request " +
                "to resolve it against. A challenge must originate from an HTTP request.");

    private string ResolvePublicBase(HttpRequest req) => _baseUrl.Resolve(req);

    private OpenIdConnectConfiguration Project(OpenIdConnectConfiguration discovered, string publicBase, PathString pathBase)
    {
        // Clone the discovered document before projecting the two front-channel values. ConfigurationManager caches
        // its instance, and mutating it would leak one request host into another host-header/proxy context.
        var projected = new OpenIdConnectConfiguration(OpenIdConnectConfiguration.Write(discovered))
        {
            Issuer = $"{publicBase}{_relativeAuthority}",
            AuthorizationEndpoint = ToPublicEndpoint(discovered.AuthorizationEndpoint, publicBase, pathBase),
            JsonWebKeySet = discovered.JsonWebKeySet,
        };
        foreach (var signingKey in discovered.SigningKeys)
        {
            projected.SigningKeys.Add(signingKey);
        }

        return projected;
    }

    // The discovered endpoint sits under the back-channel's path base; the public base already carries it.
    private static string ToPublicEndpoint(string endpoint, string publicBase, PathString pathBase)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)) return endpoint;
        var relative = uri.PathAndQuery;
        if (pathBase.HasValue && relative.StartsWith(pathBase.Value!, StringComparison.OrdinalIgnoreCase))
            relative = relative[pathBase.Value!.Length..];
        return $"{publicBase}{relative}";
    }
}
