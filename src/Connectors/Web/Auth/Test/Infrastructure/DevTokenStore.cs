using System.Diagnostics.CodeAnalysis;
using Koan.Core.Concurrency;
using Microsoft.Extensions.Options;
using Koan.Web.Auth.Connector.Test.Options;

namespace Koan.Web.Auth.Connector.Test.Infrastructure;

/// <summary>
/// The simulator's authorization codes and hash tokens. A code is held for five minutes in a bounded memo and is
/// redeemed once: redeeming removes it, so a second redemption of the same code is <c>invalid_grant</c>.
/// </summary>
public sealed class DevTokenStore : IAsyncDisposable
{
    /// <summary>How long an authorization code can be redeemed.</summary>
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);

    private const int MaxOutstandingCodes = 4096;

    public sealed class ClaimEnvelope
    {
        public HashSet<string> Roles { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Permissions { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<string>> Claims { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>What a code was issued for; redemption checks the client's <see cref="RedirectUri"/> against it.</summary>
    public sealed record Grant(UserProfile Profile, string RedirectUri, string? CodeChallenge, string? Nonce, bool IsOpenId,
        string? Issuer, ClaimEnvelope Env);

    private readonly BoundedMemo<string, Grant> _codes;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset Exp, UserProfile Profile, ClaimEnvelope Env)> _tokens = new();
    private readonly IOptions<TestProviderOptions> _options;
    private readonly JwtTokenService _jwtService;
    private readonly TimeProvider _time;

    public DevTokenStore(IOptions<TestProviderOptions> options, JwtTokenService jwtService, TimeProvider time)
    {
        _options = options;
        _jwtService = jwtService;
        _time = time;
        _codes = new BoundedMemo<string, Grant>(MaxOutstandingCodes, expireAfter: CodeLifetime, comparer: StringComparer.Ordinal, time: time);
    }

    public string IssueCode(UserProfile profile, string redirectUri, string? codeChallenge,
        ISet<string>? roles, ISet<string>? permissions, IDictionary<string, string[]>? claims,
        string? nonce, bool isOpenId, string? issuer)
    {
        var env = new ClaimEnvelope();
        if (roles != null) foreach (var r in roles) if (!string.IsNullOrWhiteSpace(r)) env.Roles.Add(r);
        if (permissions != null) foreach (var p in permissions) if (!string.IsNullOrWhiteSpace(p)) env.Permissions.Add(p);
        if (claims != null)
        {
            foreach (var kvp in claims)
            {
                if (string.IsNullOrWhiteSpace(kvp.Key)) continue;
                if (!env.Claims.TryGetValue(kvp.Key, out var list)) env.Claims[kvp.Key] = list = new List<string>();
                foreach (var v in kvp.Value ?? [])
                {
                    if (string.IsNullOrWhiteSpace(v)) continue;
                    if (!list.Contains(v)) list.Add(v);
                }
            }
        }

        var code = Guid.CreateVersion7().ToString("n");
        var grant = new Grant(profile, redirectUri, codeChallenge, nonce, isOpenId, issuer, env);
        _codes.Get(code, _ => grant);
        return code;
    }

    /// <summary>Redeems <paramref name="code"/> once: true with its grant the first time, false when unknown, expired or redeemed.</summary>
    public bool TryRedeemCode(string code, [NotNullWhen(true)] out Grant? grant)
    {
        if (_codes.TryGet(code, out var held) && _codes.Forget(code)) { grant = held; return true; }
        grant = null;
        return false;
    }

    public string IssueToken(UserProfile profile, TimeSpan ttl, ClaimEnvelope env)
    {
        var options = _options.Value;
        return options.UseJwtTokens ? _jwtService.CreateToken(profile, env, options) : IssueHashToken(profile, ttl, env);
    }

    private string IssueHashToken(UserProfile profile, TimeSpan ttl, ClaimEnvelope env)
    {
        var token = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{profile.Username}|{profile.Email}|{Guid.CreateVersion7():n}")));
        _tokens[token] = (_time.GetUtcNow().Add(ttl), profile, env);
        return token;
    }

    public bool TryGetToken(string token, out UserProfile profile, out ClaimEnvelope env)
    {
        profile = default!; env = new ClaimEnvelope();

        // Try hash-based token first (existing behavior)
        if (TryGetHashToken(token, out profile, out env))
        {
            return true;
        }

        // Try JWT validation if enabled and token looks like a JWT (has 3 parts separated by dots)
        var options = _options.Value;
        if (options.UseJwtTokens && IsJwtFormat(token))
        {
            return _jwtService.ValidateToken(token, options, out profile, out env);
        }

        return false;
    }

    private bool TryGetHashToken(string token, out UserProfile profile, out ClaimEnvelope env)
    {
        profile = default!; env = new ClaimEnvelope();
        if (!_tokens.TryGetValue(token, out var entry)) return false;
        if (entry.Exp < _time.GetUtcNow())
        {
            _tokens.TryRemove(token, out _);
            return false;
        }
        profile = entry.Profile;
        env = entry.Env;
        return true;
    }

    private static bool IsJwtFormat(string token)
    {
        // Basic check: JWT has 3 parts separated by dots
        return !string.IsNullOrWhiteSpace(token) &&
               token.Split('.').Length == 3 &&
               !token.All(char.IsDigit) && // Not a hex string
               !token.All(c => char.IsDigit(c) || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f')); // Not hex
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _codes.DisposeAsync();
}
