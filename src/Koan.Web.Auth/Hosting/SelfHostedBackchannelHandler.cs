using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core.Http;
using Koan.Web.Auth.Infrastructure;
using Koan.Web.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Web.Auth.Hosting;

/// <summary>
/// WEB-0071 — the back-channel of a SELF-HOSTED provider (relative endpoints, served by this same application, such as
/// the dev Test IdP's <c>/.testoauth</c>), and the one reader of the address the host bound (<see cref="BoundBase"/>).
/// A relative request, or one addressed to <see cref="PlaceholderBaseUri"/>, is sent at use to the bound address under
/// the request's path base (WEB-0078), through a bare client of the provider's <see cref="HttpProfile"/>
/// (<see cref="AdapterHttp.Handler(HttpProfile, TimeProvider)"/>); an absolute request passes through. Nothing is
/// resolved at boot and nothing shared is mutated: a host that has not bound an address answers a corrective error.
/// </summary>
internal sealed class SelfHostedBackchannelHandler(HttpProfile profile, IServiceProvider services, TimeProvider time)
    : DelegatingHandler(AdapterHttp.Handler(profile, time))
{
    internal const string PlaceholderHost = "koan-selfhosted.invalid";

    /// <summary>The base a client addresses a relative endpoint against; this handler sends it to the bound address.</summary>
    internal static readonly Uri PlaceholderBaseUri = new($"http://{PlaceholderHost}");

    /// <summary>
    /// The address this host bound (scheme, host and port), at which the application reaches its own endpoints: the
    /// server's addresses, else this host's configured <c>urls</c>, <c>https_ports</c> or <c>http_ports</c> (the
    /// <c>ASPNETCORE_</c>-prefixed variables arrive there through the standard hosts, and flat <c>ASPNETCORE_URLS</c>,
    /// <c>ASPNETCORE_HTTPS_PORTS</c> and <c>ASPNETCORE_HTTP_PORTS</c> keys are honored too; see
    /// <see cref="ServerAddressResolver"/>); null while none is bound. Only the configuration of the provider passed in
    /// is read, never an ambient host's: a provider without configuration has bound nothing.
    /// </summary>
    internal static string? BoundBase(IServiceProvider services)
    {
        var addresses = services.GetService<IServer>()?.Features.Get<IServerAddressesFeature>()?.Addresses;
        var configuration = services.GetService<IConfiguration>();
        return ServerAddressResolver.ResolveBase(
            addresses is { Count: > 0 } ? string.Join(';', addresses) : Setting(configuration, "urls", "ASPNETCORE_URLS"),
            Setting(configuration, "https_ports", "ASPNETCORE_HTTPS_PORTS"),
            Setting(configuration, "http_ports", "ASPNETCORE_HTTP_PORTS"));
    }

    private static string? Setting(IConfiguration? configuration, string hostKey, string flatKey)
        => configuration is null ? null : NonEmpty(configuration[hostKey]) ?? NonEmpty(configuration[flatKey]);

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is { } uri
            && (!uri.IsAbsoluteUri || string.Equals(uri.Host, PlaceholderHost, StringComparison.OrdinalIgnoreCase)))
        {
            var pathAndQuery = uri.IsAbsoluteUri
                ? uri.PathAndQuery
                : (uri.OriginalString.StartsWith('/') ? uri.OriginalString : "/" + uri.OriginalString);
            var pathBase = services.GetService<IHttpContextAccessor>()?.HttpContext?.Request.PathBase
                ?? services.GetService<KoanWebBaseUrl>()?.PathBase
                ?? PathString.Empty;
            var origin = BoundBase(services)
                ?? throw new InvalidOperationException(
                    $"Koan.Web.Auth cannot reach the self-hosted provider at '{pathAndQuery}': the host has not bound an address yet. " +
                    "Bind the application with UseUrls, ASPNETCORE_URLS or ASPNETCORE_HTTP_PORTS.");
            request.RequestUri = new Uri(origin.TrimEnd('/') + ReturnUrlPolicy.UnderPathBase(pathAndQuery, pathBase), UriKind.Absolute);
        }

        return base.SendAsync(request, cancellationToken);
    }
}
