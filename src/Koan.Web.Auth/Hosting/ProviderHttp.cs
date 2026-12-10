using Koan.Core.Http;
using Koan.Web.Auth.Options;
using Koan.Web.Auth.Providers;

namespace Koan.Web.Auth.Hosting;

/// <summary>
/// The HTTP an OIDC or OAuth2 provider's back-channel speaks (discovery, token, userinfo, keys): the definition's
/// <see cref="AuthProviderDefinition.Http"/>, or the layer's one default. A provider at an absolute address declares it
/// on its node, whose bound client is the handler both maintained schemes receive (<c>BackchannelHttpHandler</c>),
/// routed at the authority (OIDC) or token endpoint (OAuth2). A self-hosted provider (relative endpoints, served by this
/// same application) declares no route: its back-channel is <see cref="SelfHostedBackchannelHandler"/>, which reads the
/// bound address at use.
/// </summary>
internal static class ProviderHttp
{
    /// <summary>
    /// The layer default: 30 s per call, the protocol's secret query keys and the DPoP proof header never captured,
    /// provider bodies never read for codes or waits (no <c>ReadCodes</c>, no <c>RetryWait</c>), at most 1 MiB per
    /// response, and no credential header: the client secret travels in the protocol's own request body.
    /// </summary>
    public static HttpProfile Default { get; } = new()
    {
        Timeout = TimeSpan.FromSeconds(30),
        SecretHeaders = ["DPoP"],
        SecretQueryKeys = ["code", "code_verifier", "client_secret", "client_assertion", "access_token", "id_token", "refresh_token"],
        MaxResponseBytes = 1024 * 1024,
    };

    /// <summary>
    /// True when this application serves the provider: its authority (OIDC), or its token or userinfo endpoint (OAuth2),
    /// is relative.
    /// </summary>
    public static bool SelfHosted(string protocol, ProviderOptions options) => protocol switch
    {
        AuthProviderProtocols.Oidc => Relative(options.Authority),
        AuthProviderProtocols.OAuth2 => Relative(options.TokenEndpoint) || Relative(options.UserInfoEndpoint),
        _ => false
    };

    /// <summary>
    /// The network route the provider's back-channel is bound to, or null when it has none: a self-hosted provider, or
    /// a protocol without a back-channel endpoint.
    /// </summary>
    public static string? Route(string protocol, ProviderOptions options)
    {
        if (SelfHosted(protocol, options)) return null;
        var endpoint = protocol switch
        {
            AuthProviderProtocols.Oidc => options.Authority,
            AuthProviderProtocols.OAuth2 => options.TokenEndpoint,
            _ => null
        };
        return string.IsNullOrWhiteSpace(endpoint) ? null : endpoint;
    }

    /// <summary>
    /// True when <paramref name="endpoint"/> is set and is not an absolute http or https URL. A rooted path such as
    /// <c>/auth/token</c> is relative on every platform (<see cref="HttpAddress"/>).
    /// </summary>
    public static bool Relative(string? endpoint)
        => !string.IsNullOrWhiteSpace(endpoint) && !HttpAddress.IsAbsolute(endpoint);
}
