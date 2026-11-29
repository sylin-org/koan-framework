using System.Text;
using System.Text.RegularExpressions;

namespace Koan.AI.Resilience;

/// <summary>
/// Removes credentials from provider-supplied text before it can reach an exception, a log line, or a Problem body:
/// the exact credential values the request carried, plus anything shaped like an OpenAI/Anthropic (<c>sk-</c>),
/// Google (<c>AIza</c>), Zhipu GLM (<c>{32 hex}.{secret}</c>) or bearer key, and credential query parameters.
/// The result is single-line and bounded.
/// </summary>
internal static partial class AiSecretRedactor
{
    /// <summary>Exact-value scrubbing ignores shorter values, which cannot be credentials and would shred ordinary text.</summary>
    private const int MinimumSecretLength = 4;

    [GeneratedRegex(@"sk-[A-Za-z0-9_\-\*\.]{6,}", RegexOptions.CultureInvariant)]
    private static partial Regex SkKey();

    [GeneratedRegex(@"AIza[0-9A-Za-z_\-]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex GoogleKey();

    [GeneratedRegex(@"\b[0-9a-fA-F]{32}\.[A-Za-z0-9]{8,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex ZhipuKey();

    [GeneratedRegex(@"\bBearer\s+[A-Za-z0-9._~+/=\-]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex BearerToken();

    /// <summary>OpenAI organization (<c>org-...</c>) and project (<c>proj_...</c>) ids, which a 403 can echo.</summary>
    [GeneratedRegex(@"\b(?:org-|proj_)[A-Za-z0-9]{16,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex OpenAiAccountId();

    [GeneratedRegex(@"([?&](?:key|api_key|apikey)=)[^&\s""']+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CredentialQuery();

    /// <summary>
    /// Returns <paramref name="text"/> with every value in <paramref name="knownSecrets"/> and every key-shaped token
    /// replaced, control characters collapsed to spaces, and the length bounded to <paramref name="maxLength"/>.
    /// Returns null for null or whitespace input.
    /// </summary>
    public static string? Redact(string? text, IReadOnlyCollection<string> knownSecrets, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var value = text;
        foreach (var secret in knownSecrets)
        {
            if (secret is { Length: >= MinimumSecretLength })
            {
                value = value.Replace(secret, AiResilienceConstants.Redaction.Replacement, StringComparison.Ordinal);
            }
        }

        value = SkKey().Replace(value, AiResilienceConstants.Redaction.Replacement);
        value = GoogleKey().Replace(value, AiResilienceConstants.Redaction.Replacement);
        value = ZhipuKey().Replace(value, AiResilienceConstants.Redaction.Replacement);
        value = BearerToken().Replace(value, AiResilienceConstants.Redaction.Replacement);
        value = OpenAiAccountId().Replace(value, AiResilienceConstants.Redaction.Replacement);
        value = CredentialQuery().Replace(value, "$1" + AiResilienceConstants.Redaction.Replacement);

        var builder = new StringBuilder(Math.Min(value.Length, maxLength));
        foreach (var ch in value)
        {
            if (builder.Length >= maxLength)
            {
                break;
            }

            builder.Append(char.IsControl(ch) ? ' ' : ch);
        }

        var result = builder.ToString().Trim();
        return result.Length == 0 ? null : result;
    }

    /// <summary>
    /// Collects the credential values a request carried in its credential headers (<c>Authorization</c> and
    /// <c>Proxy-Authorization</c> with or without a scheme, <c>x-api-key</c>, <c>x-goog-api-key</c>, <c>api-key</c>,
    /// <c>OpenAI-Organization</c>, <c>OpenAI-Project</c>, and each <c>Cookie</c> value) and credential query parameters,
    /// so they can be scrubbed by exact value even when they match no key pattern.
    /// </summary>
    public static IReadOnlyCollection<string> CollectSecrets(HttpRequestMessage? request)
    {
        if (request is null)
        {
            return [];
        }

        var secrets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var header in AiResilienceConstants.Headers.Credentials)
        {
            if (!request.Headers.TryGetValues(header, out var values))
            {
                continue;
            }

            foreach (var raw in values)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                var trimmed = raw.Trim();
                secrets.Add(trimmed);
                var space = trimmed.IndexOf(' ');
                if (space > 0 && space < trimmed.Length - 1)
                {
                    secrets.Add(trimmed[(space + 1)..].Trim());
                }

                if (string.Equals(header, AiResilienceConstants.Headers.Cookie, StringComparison.OrdinalIgnoreCase))
                {
                    AddCookieValues(trimmed, secrets);
                }
            }
        }

        var query = request.RequestUri is { IsAbsoluteUri: true } uri ? uri.Query : null;
        if (!string.IsNullOrEmpty(query))
        {
            foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var equals = pair.IndexOf('=');
                if (equals <= 0 || equals == pair.Length - 1)
                {
                    continue;
                }

                var name = pair[..equals];
                if (AiResilienceConstants.Query.CredentialParameters.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    var secret = pair[(equals + 1)..];
                    secrets.Add(secret);
                    secrets.Add(Uri.UnescapeDataString(secret));
                }
            }
        }

        return secrets;
    }

    /// <summary>Adds each <c>name=value</c> cookie's value, so a provider echoing one session cookie is scrubbed too.</summary>
    private static void AddCookieValues(string cookieHeader, HashSet<string> secrets)
    {
        foreach (var pair in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = pair.IndexOf('=');
            if (equals > 0 && equals < pair.Length - 1)
            {
                secrets.Add(pair[(equals + 1)..].Trim());
            }
        }
    }
}
