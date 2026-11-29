using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>
/// AWS Signature Version 4 primitives, written from the public specification (canonical request, string to sign,
/// HMAC-SHA256 signing-key chain) and checked against AWS's own published S3 examples
/// (<c>S3SigV4KnownAnswerSpec</c>). Nothing here is shared with, or derived from, the SDK under test.
/// </summary>
public static class S3SigV4
{
    public const string Algorithm = "AWS4-HMAC-SHA256";
    public const string Service = "s3";
    public const string Terminator = "aws4_request";
    public const string UnsignedPayload = "UNSIGNED-PAYLOAD";
    public const string StreamingPayloadPrefix = "STREAMING-";
    public const string AmzDateFormat = "yyyyMMdd'T'HHmmss'Z'";
    public const string ScopeDateFormat = "yyyyMMdd";
    public const string SecretPrefix = "AWS4";

    /// <summary>The SHA-256 of an empty payload, the value a body-less signed request carries.</summary>
    public static readonly string EmptyPayloadHash = Sha256Hex([]);

    public static string Sha256Hex(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static string Sha256Hex(string text) => Sha256Hex(Encoding.UTF8.GetBytes(text));

    public static byte[] Hmac(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));

    /// <summary><c>kSigning = HMAC(HMAC(HMAC(HMAC("AWS4" + secret, date), region), service), "aws4_request")</c>.</summary>
    public static byte[] SigningKey(string secretKey, string scopeDate, string region, string service)
    {
        var dateKey = Hmac(Encoding.UTF8.GetBytes(SecretPrefix + secretKey), scopeDate);
        var regionKey = Hmac(dateKey, region);
        var serviceKey = Hmac(regionKey, service);
        return Hmac(serviceKey, Terminator);
    }

    public static string Scope(string scopeDate, string region, string service)
        => $"{scopeDate}/{region}/{service}/{Terminator}";

    public static string CanonicalRequest(
        string method,
        string canonicalUri,
        string canonicalQuery,
        string canonicalHeaders,
        string signedHeaders,
        string payloadHash)
        => string.Join('\n', method, canonicalUri, canonicalQuery, canonicalHeaders, signedHeaders, payloadHash);

    public static string StringToSign(string amzDate, string scope, string canonicalRequest)
        => string.Join('\n', Algorithm, amzDate, scope, Sha256Hex(canonicalRequest));

    public static string Signature(byte[] signingKey, string stringToSign)
        => Convert.ToHexStringLower(Hmac(signingKey, stringToSign));

    /// <summary>
    /// The specification's <c>UriEncode</c>: every byte except the unreserved set <c>A-Z a-z 0-9 - _ . ~</c> becomes
    /// <c>%XX</c> (upper-case hex); <c>/</c> is kept only when <paramref name="encodeSlash"/> is false (object paths).
    /// </summary>
    public static string UriEncode(string value, bool encodeSlash)
    {
        var builder = new StringBuilder(value.Length * 2);
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            var unreserved = c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_' or '.' or '~';
            if (unreserved || (c == '/' && !encodeSlash))
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Canonical URI for S3: the path as the client sent it, each segment decoded once and re-encoded once (S3 does
    /// not normalize or double-encode). A client that encodes a key differently from the specification therefore
    /// fails verification, as it would against Amazon S3.
    /// </summary>
    public static string CanonicalUri(string rawPath)
    {
        if (string.IsNullOrEmpty(rawPath)) return "/";
        var segments = rawPath.Split('/');
        for (var index = 0; index < segments.Length; index++)
        {
            segments[index] = UriEncode(Uri.UnescapeDataString(segments[index]), encodeSlash: true);
        }

        return string.Join('/', segments);
    }

    /// <summary>Canonical query string: each decoded name and value re-encoded, sorted by name then value.</summary>
    public static string CanonicalQuery(IEnumerable<KeyValuePair<string, string>> decodedParameters, string? exclude = null)
    {
        var encoded = new List<(string Name, string Value)>();
        foreach (var (name, value) in decodedParameters)
        {
            if (exclude is not null && string.Equals(name, exclude, StringComparison.Ordinal)) continue;
            encoded.Add((UriEncode(name, encodeSlash: true), UriEncode(value, encodeSlash: true)));
        }

        encoded.Sort(static (left, right) =>
        {
            var byName = string.CompareOrdinal(left.Name, right.Name);
            return byName != 0 ? byName : string.CompareOrdinal(left.Value, right.Value);
        });
        return string.Join('&', encoded.Select(static pair => pair.Name + "=" + pair.Value));
    }

    /// <summary>
    /// Canonical headers for the named signed headers: lower-case name, value trimmed with inner whitespace runs
    /// collapsed, one <c>name:value\n</c> line each, in signed-header order (which the client must send sorted).
    /// Returns null when a signed header is absent from the request.
    /// </summary>
    public static string? CanonicalHeaders(IReadOnlyList<string> signedHeaders, Func<string, string?> header)
    {
        var builder = new StringBuilder();
        foreach (var name in signedHeaders)
        {
            var value = header(name);
            if (value is null) return null;
            builder.Append(name).Append(':').Append(CollapseWhitespace(value)).Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>Parses the raw (still percent-encoded) query of a request into decoded name/value pairs.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ParseQuery(string rawQuery)
    {
        var parameters = new List<KeyValuePair<string, string>>();
        if (string.IsNullOrEmpty(rawQuery)) return parameters;
        foreach (var part in rawQuery.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=');
            var name = separator < 0 ? part : part[..separator];
            var value = separator < 0 ? "" : part[(separator + 1)..];
            parameters.Add(new KeyValuePair<string, string>(Uri.UnescapeDataString(name), Uri.UnescapeDataString(value)));
        }

        return parameters;
    }

    public static bool TryParseAmzDate(string? value, out DateTimeOffset instant)
        => DateTimeOffset.TryParseExact(
            value,
            AmzDateFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out instant);

    /// <summary>Constant-time comparison of two lower-case hex signatures.</summary>
    public static bool SignaturesEqual(string expected, string presented)
        => CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected),
            Encoding.ASCII.GetBytes(presented.ToLowerInvariant()));

    private static string CollapseWhitespace(string value)
    {
        var trimmed = value.Trim();
        var builder = new StringBuilder(trimmed.Length);
        var previousWasSpace = false;
        foreach (var c in trimmed)
        {
            if (c is ' ' or '\t')
            {
                if (!previousWasSpace) builder.Append(' ');
                previousWasSpace = true;
            }
            else
            {
                builder.Append(c);
                previousWasSpace = false;
            }
        }

        return builder.ToString();
    }
}
