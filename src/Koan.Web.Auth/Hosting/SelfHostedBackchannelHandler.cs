using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Koan.Web.Auth.Infrastructure;
using Koan.Web.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Web.Auth.Hosting;

/// <summary>
/// Resolves self-hosted relative backchannel request URIs per outgoing <see cref="HttpRequestMessage"/>
/// without mutating the shared singleton <see cref="Microsoft.AspNetCore.Authentication.OAuth.OAuthOptions"/>
/// or <see cref="HttpClient.BaseAddress"/>.
/// </summary>
internal sealed class SelfHostedBackchannelHandler(
    HttpMessageHandler innerHandler,
    IServiceProvider services) : DelegatingHandler(innerHandler)
{
    internal const string PlaceholderHost = "koan-selfhosted.invalid";
    internal static readonly Uri PlaceholderBaseUri = new($"http://{PlaceholderHost}");

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is { } uri
            && (!uri.IsAbsoluteUri
                || string.Equals(uri.Host, PlaceholderHost, StringComparison.OrdinalIgnoreCase)))
        {
            var pathAndQuery = uri.IsAbsoluteUri
                ? uri.PathAndQuery
                : (uri.OriginalString.StartsWith('/') ? uri.OriginalString : "/" + uri.OriginalString);

            var http = services.GetService<IHttpContextAccessor>();
            var baseUrl = services.GetService<KoanWebBaseUrl>();
            var server = services.GetService<IServer>();

            var pathBase = http?.HttpContext?.Request.PathBase ?? baseUrl?.PathBase ?? PathString.Empty;
            var resolvedPath = ReturnUrlPolicy.UnderPathBase(pathAndQuery, pathBase);
            var origin = (server is not null ? AuthSchemeSeeder.ResolveSelfHostedBackchannelBase(server) : null)
                ?? (baseUrl?.Current is { } current && Uri.TryCreate(current, UriKind.Absolute, out var currentUri)
                    ? currentUri.GetLeftPart(UriPartial.Authority)
                    : null)
                ?? "http://localhost";

            request.RequestUri = new Uri(origin.TrimEnd('/') + resolvedPath, UriKind.Absolute);
        }

        return base.SendAsync(request, cancellationToken);
    }
}
