using Koan.Data.Abstractions.Sources;

namespace Koan.Data.Vector.SearchEngine;

/// <summary>Resolved endpoint, credentials, and source policy for a search-engine vector route.</summary>
public sealed record SearchEngineRoute(
    string Source,
    Uri Endpoint,
    string? ApiKey,
    string? Username,
    string? Password,
    DataSourcePlan Policy)
{
    public static SearchEngineRoute Create(
        string source,
        string endpoint,
        string? apiKey,
        string? username,
        string? password,
        DataSourcePlan policy,
        string displayName = "Search engine") =>
        new(source, NormalizeEndpoint(endpoint, displayName), apiKey, username, password, policy);

    public static Uri NormalizeEndpoint(string? endpoint, string displayName = "Search engine")
    {
        if (!Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException(
                $"{displayName} endpoint '{endpoint}' must be an absolute HTTP or HTTPS URI.");
        var builder = new UriBuilder(uri)
        {
            Path = uri.AbsolutePath.TrimEnd('/') + "/",
            Query = string.Empty,
            Fragment = string.Empty
        };
        return builder.Uri;
    }
}
