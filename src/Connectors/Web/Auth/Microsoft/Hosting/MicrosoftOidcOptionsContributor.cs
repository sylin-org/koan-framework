using System.IdentityModel.Tokens.Jwt;
using Koan.Web.Auth.Hosting;
using Koan.Web.Auth.Options;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Koan.Web.Auth.Connector.Microsoft.Hosting;

/// <summary>
/// Enforces tenant-aware <c>iss</c> and <c>tid</c> validation for Microsoft Entra ID OIDC authorities
/// (<c>/common/v2.0</c>, <c>/organizations/v2.0</c>, <c>/consumers/v2.0</c>, and pinned tenant GUIDs).
/// </summary>
public sealed class MicrosoftOidcOptionsContributor : IOidcOptionsContributor
{
    public static readonly Guid ConsumersTenantId = new("9188040d-6c67-4c5b-b112-36a304b66dad");

    public string ProviderId => "microsoft";

    public void Configure(OpenIdConnectOptions options, ProviderOptions config)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.TokenValidationParameters.IssuerValidator is not null)
            return;

        if (!TryParseAuthority(options.Authority, out var authorityUri, out var segment, out var hasV2))
            return;

        if (Guid.TryParse(segment, out var pinnedTid) && pinnedTid != Guid.Empty)
        {
            options.TokenValidationParameters.IssuerValidator = (issuer, token, _)
                => ValidatePinnedTenant(issuer, token, authorityUri, pinnedTid, hasV2);
            return;
        }

        if (string.Equals(segment, "common", StringComparison.OrdinalIgnoreCase)
            || string.Equals(segment, "organizations", StringComparison.OrdinalIgnoreCase)
            || string.Equals(segment, "consumers", StringComparison.OrdinalIgnoreCase))
        {
            var policy = segment.ToLowerInvariant();
            options.TokenValidationParameters.IssuerValidator = (issuer, token, _)
                => ValidateMultiTenant(issuer, token, authorityUri, policy);
        }
    }

    private static string ValidatePinnedTenant(
        string? issuer,
        SecurityToken token,
        Uri authorityUri,
        Guid pinnedTid,
        bool hasV2)
    {
        if (!TryParseIssuerUri(issuer, authorityUri.Host, out var segments))
            throw InvalidIssuer(issuer, "Microsoft Entra ID token issuer is not a valid HTTPS origin for the configured authority.");

        var expectedCount = hasV2 ? 2 : 1;
        if (segments.Length != expectedCount
            || !Guid.TryParse(segments[0], out var issTid)
            || issTid != pinnedTid
            || !string.Equals(segments[0], pinnedTid.ToString("D"), StringComparison.OrdinalIgnoreCase)
            || (hasV2 && !string.Equals(segments[1], "v2.0", StringComparison.OrdinalIgnoreCase)))
        {
            throw InvalidIssuer(issuer, $"Microsoft Entra ID token issuer '{issuer}' does not match pinned tenant '{pinnedTid:D}'.");
        }

        var tidRaw = ExtractTid(token);
        if (tidRaw is not null && (!Guid.TryParse(tidRaw, out var tokenTid) || tokenTid != pinnedTid))
            throw InvalidIssuer(issuer, $"Microsoft Entra ID token 'tid' claim '{tidRaw}' does not match pinned tenant '{pinnedTid:D}'.");

        return issuer!;
    }

    private static string ValidateMultiTenant(
        string? issuer,
        SecurityToken token,
        Uri authorityUri,
        string policy)
    {
        var tidRaw = ExtractTid(token);
        if (!Guid.TryParse(tidRaw, out var tid) || tid == Guid.Empty)
            throw InvalidIssuer(issuer, "Microsoft Entra ID multi-tenant token is missing a valid 'tid' claim.");

        switch (policy)
        {
            case "organizations" when tid == ConsumersTenantId:
                throw InvalidIssuer(issuer, "Microsoft Entra ID 'organizations' authority rejects consumer (MSA) tenant tokens.");
            case "consumers" when tid != ConsumersTenantId:
                throw InvalidIssuer(issuer, "Microsoft Entra ID 'consumers' authority requires the consumer (MSA) tenant.");
        }

        if (!TryParseIssuerUri(issuer, authorityUri.Host, out var segments))
            throw InvalidIssuer(issuer, "Microsoft Entra ID token issuer is not a valid HTTPS origin for the configured authority.");

        if (segments.Length != 2
            || !Guid.TryParse(segments[0], out var issTid)
            || issTid != tid
            || !string.Equals(segments[1], "v2.0", StringComparison.OrdinalIgnoreCase))
        {
            throw InvalidIssuer(issuer, $"Microsoft Entra ID token issuer '{issuer}' does not match token 'tid' '{tid:D}'.");
        }

        return issuer!;
    }

    private static string? ExtractTid(SecurityToken token)
    {
        if (token is JsonWebToken jwt)
            return jwt.TryGetClaim("tid", out var claim) ? claim.Value : null;

        if (token is JwtSecurityToken legacy)
            return legacy.Claims.FirstOrDefault(c => c.Type == "tid")?.Value;

        return null;
    }

    private static bool TryParseAuthority(string? authority, out Uri authorityUri, out string segment, out bool hasV2)
    {
        authorityUri = null!;
        segment = string.Empty;
        hasV2 = false;

        if (string.IsNullOrWhiteSpace(authority)
            || !Uri.TryCreate(authority, UriKind.Absolute, out authorityUri!)
            || !string.Equals(authorityUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var segments = authorityUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 1)
        {
            segment = segments[0];
            hasV2 = false;
            return true;
        }

        if (segments.Length == 2 && string.Equals(segments[1], "v2.0", StringComparison.OrdinalIgnoreCase))
        {
            segment = segments[0];
            hasV2 = true;
            return true;
        }

        return false;
    }

    private static bool TryParseIssuerUri(string? issuer, string expectedHost, out string[] segments)
    {
        segments = [];
        if (string.IsNullOrWhiteSpace(issuer))
            return false;

        if (issuer.IndexOfAny(['?', '#', '\\', '%']) >= 0)
            return false;

        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var issUri))
            return false;

        if (!string.Equals(issUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !issUri.IsDefaultPort
            || !string.IsNullOrEmpty(issUri.UserInfo)
            || !string.IsNullOrEmpty(issUri.Query)
            || !string.IsNullOrEmpty(issUri.Fragment)
            || !string.Equals(issUri.Host, expectedHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var schemeSep = issuer.IndexOf("://", StringComparison.Ordinal);
        if (schemeSep < 0) return false;
        var pathStart = issuer.IndexOf('/', schemeSep + 3);
        if (pathStart < 0) return false;
        var rawPath = issuer[pathStart..];
        if (rawPath.Contains("//", StringComparison.Ordinal))
            return false;

        var rawSegments = rawPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (rawSegments.Any(s => s is "." or ".."))
            return false;

        segments = issUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return rawSegments.Length == segments.Length;
    }

    private static SecurityTokenInvalidIssuerException InvalidIssuer(string? issuer, string message)
        => new(message) { InvalidIssuer = issuer };
}
