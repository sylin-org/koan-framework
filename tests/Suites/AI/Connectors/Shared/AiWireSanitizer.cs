using System.Text.RegularExpressions;

namespace Koan.AI.Connectors.Testing;

/// <summary>
/// Pure, self-contained scrubbing for recorded live fixtures: it removes credential and identity headers, replaces IP
/// addresses and anything key-shaped, and masks credential query parameters. It depends on nothing but the BCL so every
/// connector suite links the same rules; each suite carries a spec proving them.
/// </summary>
public static partial class AiWireSanitizer
{
    /// <summary>What a removed or masked secret becomes.</summary>
    public const string Redacted = "[redacted]";

    /// <summary>What an IPv4 address becomes.</summary>
    public const string RedactedIPv4 = "0.0.0.0";

    /// <summary>What an IPv6 address becomes.</summary>
    public const string RedactedIPv6 = "::";

    /// <summary>Headers dropped from a fixture entirely (case-insensitive): credentials, account identity, cookies,
    /// and client addresses.</summary>
    public static readonly IReadOnlySet<string> RemovedHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization",
        "Proxy-Authorization",
        "x-api-key",
        "x-goog-api-key",
        "api-key",
        "OpenAI-Organization",
        "OpenAI-Project",
        "anthropic-organization-id",
        "Cookie",
        "Set-Cookie",
        "X-Forwarded-For",
        "X-Real-IP",
        "Forwarded",
        "CF-Connecting-IP",
        "True-Client-IP"
    };

    [GeneratedRegex(@"sk-[A-Za-z0-9_\-\*\.]{6,}", RegexOptions.CultureInvariant)]
    private static partial Regex SkKey();

    [GeneratedRegex(@"AIza[0-9A-Za-z_\-]{20,}", RegexOptions.CultureInvariant)]
    private static partial Regex GoogleKey();

    [GeneratedRegex(@"\b[0-9a-fA-F]{32}\.[A-Za-z0-9]{8,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex ZhipuKey();

    [GeneratedRegex(@"\bBearer\s+[A-Za-z0-9._~+/=\-]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex BearerToken();

    [GeneratedRegex(@"([?&](?:key|api_key|apikey|access_token)=)[^&\s""'#]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex CredentialQuery();

    // Bounded so a dotted run longer than four octets (a version such as 1.2.3.4.5) is left alone, while an address that
    // ends a sentence ("from 203.0.113.7.") or sits in punctuation ("(203.0.113.7)") is still replaced.
    [GeneratedRegex(@"(?<![0-9A-Za-z]|[0-9A-Za-z]\.)(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?:\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)){3}(?![0-9A-Za-z]|\.[0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex IPv4();

    // Full eight-group form, or any compressed form containing "::" with at least one group; bounded by non-alphanumerics
    // so identifiers such as "openai::member-1" or times such as "12:30:45" are left alone.
    [GeneratedRegex(@"(?<![0-9A-Za-z:])(?:(?:[0-9A-Fa-f]{1,4}:){7}[0-9A-Fa-f]{1,4}|(?:[0-9A-Fa-f]{1,4}(?::[0-9A-Fa-f]{1,4}){0,6})?::(?:[0-9A-Fa-f]{1,4}(?::[0-9A-Fa-f]{1,4}){0,6})?)(?![0-9A-Za-z:])", RegexOptions.CultureInvariant)]
    private static partial Regex IPv6();

    /// <summary>Whether a header named <paramref name="name"/> is dropped from fixtures.</summary>
    public static bool IsRemovedHeader(string name) => RemovedHeaders.Contains(name.Trim());

    /// <summary>The headers that survive into a fixture, values scrubbed by <see cref="SanitizeText"/>, sorted by name.</summary>
    public static IReadOnlyDictionary<string, string> SanitizeHeaders(IEnumerable<KeyValuePair<string, string>> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        var result = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in headers)
        {
            if (string.IsNullOrWhiteSpace(name) || IsRemovedHeader(name))
            {
                continue;
            }

            result[name] = SanitizeText(value);
        }

        return result;
    }

    /// <summary>A query string with credential parameters (<c>key</c>, <c>api_key</c>, <c>apikey</c>,
    /// <c>access_token</c>) masked and every other value scrubbed by <see cref="SanitizeText"/>.</summary>
    public static string SanitizeQuery(string? query) => string.IsNullOrEmpty(query) ? string.Empty : SanitizeText(query);

    /// <summary>
    /// <paramref name="text"/> with <c>sk-</c>, <c>AIza</c>, Zhipu <c>{32 hex}.{secret}</c>, and bearer tokens replaced
    /// by <see cref="Redacted"/>, credential query parameters masked, IPv4 addresses replaced by
    /// <see cref="RedactedIPv4"/>, and IPv6 addresses by <see cref="RedactedIPv6"/>. Null becomes empty.
    /// </summary>
    public static string SanitizeText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var value = CredentialQuery().Replace(text, "$1" + Redacted);
        value = SkKey().Replace(value, Redacted);
        value = GoogleKey().Replace(value, Redacted);
        value = ZhipuKey().Replace(value, Redacted);
        value = BearerToken().Replace(value, Redacted);
        value = IPv4().Replace(value, RedactedIPv4);
        value = IPv6().Replace(value, RedactedIPv6);
        return value;
    }
}
