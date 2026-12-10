using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Koan.Core;

namespace Koan.Web;

/// <summary>
/// Web-specific infrastructure utilities for Koan Framework applications.
/// Mirrors the KoanEnv pattern for environment detection, providing web-specific capabilities.
/// </summary>
public static class KoanWeb
{
    /// <summary>
    /// URL resolution utilities for container-aware web applications.
    /// </summary>
    public static class Urls
    {
        /// <summary>
        /// The application's base URL. When <c>Koan:Web:ApplicationUrl</c> is set this is that value, normalised the
        /// way <see cref="Hosting.KoanWebBaseUrl"/> holds it (scheme, host, port when not the default, decoded path,
        /// no trailing slash) and authoritative for the pipeline and every absolute URL Koan writes (WEB-0078).
        /// Otherwise it is a display value for logs and boot reports: the first entry of the host's <c>urls</c> setting
        /// (what Kestrel binds; <c>ASPNETCORE_URLS</c> arrives there through the standard hosts) with
        /// container-internal wildcards (0.0.0.0, +, *) replaced by localhost, or Koan's conventional default.
        /// Inside a request, prefer <see cref="Hosting.KoanWebBaseUrl.Resolve(Microsoft.AspNetCore.Http.HttpContext)"/>,
        /// which also knows the URL the application accepted (WEB-0081) and derives from the live request when there is
        /// neither.
        /// </summary>
        /// <param name="cfg">Configuration instance (optional)</param>
        /// <param name="env">Host environment (optional)</param>
        /// <returns>Base URL like "https://www.example.com/app" or "http://localhost:5080"</returns>
        public static string Base(IConfiguration? cfg = null, IHostEnvironment? env = null)
        {
            // 1. The configured public URL (authoritative; see KoanWebBaseUrl)
            var configUrl = Configuration.Read<string?>(cfg, Infrastructure.ConfigurationConstants.Web.Section + ":" + Infrastructure.ConfigurationConstants.Web.Keys.ApplicationUrl, null);
            if (!string.IsNullOrEmpty(configUrl))
            {
                return Hosting.KoanWebBaseUrl.TryNormalize(configUrl, out var normalized) ? normalized! : NormalizeUrl(configUrl);
            }

            // 2. The URLs the host binds, read from its configuration as Kestrel reads them: "urls" (UseUrls, and the
            //    ASPNETCORE_URLS variable in the standard hosts), then a flat ASPNETCORE_URLS key.
            var aspNetCoreUrls = Configuration.Read<string?>(cfg, "urls", null)
                               ?? Configuration.Read<string?>(cfg, "ASPNETCORE_URLS", null);
            if (!string.IsNullOrEmpty(aspNetCoreUrls))
            {
                return ParseAspNetCoreUrls(aspNetCoreUrls);
            }

            // 3. Fallback based on environment detection
            // Container default: 5080 (common Koan convention)
            // Development default: 5000 (ASP.NET Core default)
            return KoanEnv.InContainer ? "http://localhost:5080" : "http://localhost:5000";
        }

        /// <summary>
        /// Builds a full URL from a relative path.
        /// </summary>
        /// <param name="path">Relative path like "/swagger" or ".koan"</param>
        /// <param name="cfg">Configuration instance (optional)</param>
        /// <param name="env">Host environment (optional)</param>
        /// <returns>Full URL like "http://localhost:5080/swagger"</returns>
        public static string Build(string path, IConfiguration? cfg = null, IHostEnvironment? env = null)
        {
            var baseUrl = Base(cfg, env);
            var normalizedPath = path.TrimStart('/');
            return $"{baseUrl}/{normalizedPath}";
        }

        private static string ParseAspNetCoreUrls(string aspNetCoreUrls)
        {
            // Parse first URL from semicolon-separated list
            var parts = aspNetCoreUrls.Split(new[] { ';', ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var firstUrl = parts.FirstOrDefault(p => p.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                                                   || p.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                          ?? parts.FirstOrDefault();

            if (string.IsNullOrWhiteSpace(firstUrl))
            {
                return "http://localhost:5000"; // Ultimate fallback
            }

            // Replace Kestrel wildcards before parsing URI (Uri.TryCreate fails with +, *, etc.)
            var normalizedUrl = firstUrl
                .Replace("://+:", "://localhost:")
                .Replace("://*:", "://localhost:")
                .Replace("://0.0.0.0:", "://localhost:")
                .Replace("://[::]:", "://localhost:");

            if (!Koan.Core.Http.HttpAddress.TryAbsolute(normalizedUrl, out var baseUri))
            {
                return "http://localhost:5000"; // Ultimate fallback
            }

            return BuildUrlFromUri(baseUri);
        }

        private static string BuildUrlFromUri(Uri uri)
        {
            var scheme = uri.Scheme;
            var host = uri.Host;
            var port = uri.Port;

            // Replace container-internal wildcards with localhost
            if (string.IsNullOrWhiteSpace(host) || host == "0.0.0.0" || host == "+" || host == "*")
            {
                host = "localhost";
            }

            // Include port unless it's the default for the scheme
            var includePort = (scheme == Uri.UriSchemeHttp && port != 80)
                           || (scheme == Uri.UriSchemeHttps && port != 443);

            return includePort ? $"{scheme}://{host}:{port}" : $"{scheme}://{host}";
        }

        private static string NormalizeUrl(string url)
        {
            if (!Koan.Core.Http.HttpAddress.TryAbsolute(url, out var uri))
            {
                return url.TrimEnd('/'); // Return as-is if not parseable
            }

            return BuildUrlFromUri(uri).TrimEnd('/');
        }
    }
}
