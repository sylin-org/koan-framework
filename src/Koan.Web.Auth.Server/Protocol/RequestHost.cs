using Koan.Web.Auth.Server.Options;
using Koan.Web.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Web.Auth.Server.Protocol;

/// <summary>
/// Resolves the Authorization Server's public origin, where its endpoints and the application's pages are reached.
/// Prefers the configured <see cref="AuthServerOptions.Issuer"/> (an explicit override), then the application's
/// canonical base URL (<c>Koan:Web:ApplicationUrl</c>, WEB-0078 — authoritative and host-spoof-proof behind a proxy,
/// path included — else the URL the application accepted, WEB-0081, else the live request host where the host allows
/// it), resolved by <see cref="KoanWebBaseUrl.Resolve(HttpContext)"/> alone — so the endpoint URLs the AS advertises match the host the client actually reached. The
/// issuer identifier is <see cref="AuthServerIssuer"/>'s.
/// </summary>
internal static class RequestHost
{
    /// <summary>The AS's public origin (the application's base URL).</summary>
    public static string Root(HttpContext ctx)
    {
        var configured = ctx.RequestServices.GetService<IOptions<AuthServerOptions>>()?.Value.Issuer;
        if (!string.IsNullOrWhiteSpace(configured)) return configured.TrimEnd('/');

        return ctx.RequestServices.GetRequiredService<KoanWebBaseUrl>().Resolve(ctx);
    }

    public static string Url(HttpContext ctx, string path) => Root(ctx) + path;

    /// <summary>The address this request came from, as the host saw it (an IPv4-mapped IPv6 address as IPv4); null when unknown.</summary>
    public static string? Address(HttpContext ctx)
    {
        var address = ctx.Connection.RemoteIpAddress;
        if (address is null) return null;
        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }
}
