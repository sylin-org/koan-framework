using Koan.Web.Auth.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Koan.Web.Auth.Connector.Test.Infrastructure;
using Koan.Web.Auth.Connector.Test.Options;
using Koan.Core.Security;

namespace Koan.Web.Auth.Connector.Test.Controllers;

[ResourceServerExempt] // SEC-0025: a provider endpoint answering its own token, not the application's resource.
public sealed class TokenController(IOptionsSnapshot<TestProviderOptions> opts, DevTokenStore store, JwtTokenService jwt, ILogger<TokenController> logger) : ControllerBase
{
    public sealed record TokenRequest(string grant_type, string? code, string? redirect_uri, string client_id, string? client_secret, string? code_verifier, string? scope);

    [HttpPost(Constants.Routes.Token)]
    public IActionResult Token([FromForm] TokenRequest req)
    {
        var o = opts.Value;

        // Handle client credentials flow
        if (string.Equals(req.grant_type, "client_credentials", StringComparison.OrdinalIgnoreCase))
        {
            return HandleClientCredentials(req, o);
        }

        // Handle authorization code flow (existing logic)
        if (!string.Equals(req.grant_type, "authorization_code", StringComparison.OrdinalIgnoreCase)) return BadRequest(new { error = "unsupported_grant_type" });
        if (string.IsNullOrWhiteSpace(req.code) || string.IsNullOrWhiteSpace(req.redirect_uri) || string.IsNullOrWhiteSpace(req.client_id)) return BadRequest(new { error = "invalid_request" });
        if (!string.Equals(req.client_id, o.ClientId, StringComparison.Ordinal) || !Matches(req.client_secret, o.ClientSecret)) return Unauthorized();

        if (!store.TryRedeemCode(req.code, out var grant)) { logger.LogDebug("TestProvider token: invalid_grant (unknown, expired or redeemed code)"); return BadRequest(new { error = "invalid_grant" }); }
        // RFC 6749 4.1.3: the code is redeemed at the redirect_uri it was issued for.
        if (!string.Equals(req.redirect_uri, grant.RedirectUri, StringComparison.Ordinal)) { logger.LogDebug("TestProvider token: redirect_uri differs from the authorization request"); return BadRequest(new { error = "invalid_grant" }); }
        // PKCE S256 when the authorization request carried a challenge.
        if (!string.IsNullOrWhiteSpace(grant.CodeChallenge) && !Pkce.Verify(req.code_verifier, grant.CodeChallenge))
        {
            logger.LogDebug("TestProvider token: PKCE verification failed");
            return BadRequest(new { error = "invalid_grant" });
        }
        var (profile, nonce, isOpenId, issuer) = (grant.Profile, grant.Nonce, grant.IsOpenId, grant.Issuer);
        var token = store.IssueToken(profile, TimeSpan.FromHours(1), grant.Env);
        logger.LogDebug("TestProvider token: issued access token for {Email}", profile.Email);
        if (isOpenId)
        {
            // OIDC: mint with the public issuer captured at the browser-facing authorization request. The token
            // exchange may intentionally arrive over the app's internal address in a container.
            if (string.IsNullOrWhiteSpace(issuer))
            {
                logger.LogWarning("TestProvider token: authorization code has no public issuer");
                return BadRequest(new { error = "invalid_grant" });
            }
            var idToken = jwt.CreateIdToken(profile, issuer, req.client_id, nonce, TimeSpan.FromHours(1));
            return Ok(new { access_token = token, token_type = "Bearer", expires_in = 3600, id_token = idToken });
        }
        return Ok(new { access_token = token, token_type = "Bearer", expires_in = 3600 });
    }

    private IActionResult HandleClientCredentials(TokenRequest req, TestProviderOptions options)
    {
        if (!options.EnableClientCredentials)
        {
            logger.LogDebug("TestProvider token: client_credentials flow is disabled");
            return BadRequest(new { error = "unsupported_grant_type" });
        }

        // Validate client credentials
        if (string.IsNullOrWhiteSpace(req.client_id) || string.IsNullOrWhiteSpace(req.client_secret))
        {
            logger.LogDebug("TestProvider token: missing client credentials");
            return BadRequest(new { error = "invalid_request" });
        }

        if (!options.RegisteredClients.TryGetValue(req.client_id, out var client) ||
            !Matches(req.client_secret, client.ClientSecret))
        {
            logger.LogDebug("TestProvider token: invalid client credentials for {ClientId}", req.client_id);
            return Unauthorized(new { error = "invalid_client" });
        }

        // Parse and validate scopes
        var requestedScopes = ParseScopes(req.scope);
        var allowedScopes = client.AllowedScopes.Intersect(options.AllowedScopes).ToArray();
        var grantedScopes = requestedScopes.Intersect(allowedScopes).ToArray();

        // Create service profile
        var serviceProfile = new UserProfile(req.client_id, $"{req.client_id}@service", null);
        var claimEnv = new DevTokenStore.ClaimEnvelope();

        // Add scopes as permissions
        foreach (var scope in grantedScopes)
            claimEnv.Permissions.Add(scope);

        // Add client-specific claims
        claimEnv.Claims["client_id"] = new List<string> { req.client_id };
        claimEnv.Claims["aud"] = new List<string> { options.JwtAudience };
        claimEnv.Claims["token_type"] = new List<string> { "service" };

        // Issue token
        var token = store.IssueToken(serviceProfile, TimeSpan.FromHours(1), claimEnv);

        logger.LogDebug("TestProvider token: issued service token for client {ClientId} with scopes {Scopes}",
            req.client_id, string.Join(",", grantedScopes));

        return Ok(new
        {
            access_token = token,
            token_type = "Bearer",
            expires_in = 3600,
            scope = string.Join(' ', grantedScopes)
        });
    }

    private string[] ParseScopes(string? scope)
    {
        if (string.IsNullOrWhiteSpace(scope))
            return [];

        return scope.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    // A presented client secret against the configured one, in fixed time; an empty secret never matches.
    private static bool Matches(string? presented, string? expected)
        => !string.IsNullOrEmpty(presented) && !string.IsNullOrEmpty(expected) && new Secret(presented) == new Secret(expected);
}

