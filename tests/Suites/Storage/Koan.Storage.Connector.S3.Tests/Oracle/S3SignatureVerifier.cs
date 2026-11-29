using System.Globalization;

namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>
/// Independent Signature Version 4 verification of S3 requests, for header authentication
/// (<c>Authorization: AWS4-HMAC-SHA256 ...</c> with <c>x-amz-content-sha256</c>) and query authentication
/// (presigned URLs, including expiry). The verifier recomputes the signature from what arrived on the wire and the
/// secret it alone holds; it never trusts anything the client says about itself.
/// </summary>
public sealed class S3SignatureVerifier
{
    public const string AuthorizationHeader = "authorization";
    public const string AmzDate = "x-amz-date";
    public const string AmzContentSha256 = "x-amz-content-sha256";
    public const string AmzHeaderPrefix = "x-amz-";
    public const string HostHeader = "host";
    public const string QueryAlgorithm = "X-Amz-Algorithm";
    public const string QueryCredential = "X-Amz-Credential";
    public const string QueryDate = "X-Amz-Date";
    public const string QueryExpires = "X-Amz-Expires";
    public const string QuerySignedHeaders = "X-Amz-SignedHeaders";
    public const string QuerySignature = "X-Amz-Signature";

    /// <summary>Amazon S3's documented clock-skew allowance for a signed request.</summary>
    public static readonly TimeSpan AllowedSkew = TimeSpan.FromMinutes(15);

    /// <summary>The longest presign expiry Signature Version 4 permits (seven days).</summary>
    public const int MaxPresignSeconds = 604_800;

    private readonly IReadOnlyDictionary<string, string> _secrets;
    private readonly string _region;
    private readonly Func<DateTimeOffset> _clock;

    public S3SignatureVerifier(IReadOnlyDictionary<string, string> secretsByAccessKey, string region, Func<DateTimeOffset> clock)
    {
        _secrets = secretsByAccessKey;
        _region = region;
        _clock = clock;
    }

    public S3AuthResult Verify(S3SignedRequest request)
    {
        var authorization = request.Header(AuthorizationHeader);
        var presigned = request.QueryValue(QueryAlgorithm) is not null;
        if (authorization is not null && presigned)
        {
            return S3AuthResult.Refused(S3AuthMode.Header, S3AuthVerdict.ConflictingAuthentication, 400,
                "InvalidArgument", "Only one auth mechanism allowed; only the X-Amz-Algorithm query parameter or the Authorization header should be specified.");
        }

        if (authorization is not null) return VerifyHeader(request, authorization);
        if (presigned) return VerifyQuery(request);
        return S3AuthResult.Refused(S3AuthMode.Anonymous, S3AuthVerdict.Anonymous, 403, "AccessDenied", "Access Denied");
    }

    private S3AuthResult VerifyHeader(S3SignedRequest request, string authorization)
    {
        const S3AuthMode mode = S3AuthMode.Header;
        var contentSha = request.Header(AmzContentSha256);
        if (!authorization.StartsWith(S3SigV4.Algorithm + " ", StringComparison.Ordinal))
        {
            return Malformed(mode, "AuthorizationHeaderMalformed", "The authorization header is not AWS4-HMAC-SHA256.", contentSha);
        }

        var fields = ParseAuthorizationFields(authorization[(S3SigV4.Algorithm.Length + 1)..]);
        if (!fields.TryGetValue("Credential", out var credential)
            || !fields.TryGetValue("SignedHeaders", out var signedHeaderList)
            || !fields.TryGetValue("Signature", out var signature))
        {
            return Malformed(mode, "AuthorizationHeaderMalformed", "The authorization header is missing Credential, SignedHeaders or Signature.", contentSha);
        }

        if (!TryParseCredential(credential, out var accessKey, out var scopeDate, out var scopeRegion, out var service, out var terminator))
        {
            return Malformed(mode, "AuthorizationHeaderMalformed", "The credential is not <key>/<date>/<region>/<service>/aws4_request.", contentSha);
        }

        if (!_secrets.TryGetValue(accessKey, out var secret))
        {
            return S3AuthResult.Refused(mode, S3AuthVerdict.UnknownAccessKey, 403, "AccessDenied",
                "The AWS Access Key Id you provided does not exist in our records.", contentSha);
        }

        if (!string.Equals(scopeRegion, _region, StringComparison.Ordinal))
        {
            return S3AuthResult.Refused(mode, S3AuthVerdict.WrongRegion, 400, "AuthorizationHeaderMalformed",
                $"The authorization header is malformed; the region '{scopeRegion}' is wrong; expecting '{_region}'.", contentSha);
        }

        if (!string.Equals(service, S3SigV4.Service, StringComparison.Ordinal) || !string.Equals(terminator, S3SigV4.Terminator, StringComparison.Ordinal))
        {
            return Malformed(mode, "AuthorizationHeaderMalformed", "The credential scope must name the s3 service and aws4_request.", contentSha);
        }

        var amzDate = request.Header(AmzDate);
        if (!S3SigV4.TryParseAmzDate(amzDate, out var signedAt) || !amzDate!.StartsWith(scopeDate, StringComparison.Ordinal))
        {
            return Malformed(mode, "AuthorizationHeaderMalformed", "x-amz-date is missing, malformed, or disagrees with the credential scope date.", contentSha);
        }

        if ((_clock() - signedAt).Duration() > AllowedSkew)
        {
            return S3AuthResult.Refused(mode, S3AuthVerdict.RequestTimeTooSkewed, 403, "RequestTimeTooSkewed",
                "The difference between the request time and the current time is too large.", contentSha);
        }

        if (contentSha is null)
        {
            return S3AuthResult.Refused(mode, S3AuthVerdict.MissingContentSha256, 400, "InvalidRequest",
                "Missing required header for this request: x-amz-content-sha256", contentSha);
        }

        if (contentSha.StartsWith(S3SigV4.StreamingPayloadPrefix, StringComparison.Ordinal))
        {
            // Minio 7.0.0 never sends aws-chunked bodies (measured: it signs the full body hash over HTTP and sends
            // UNSIGNED-PAYLOAD over HTTPS). Refusing loudly means a future client that switches framing fails here
            // instead of having chunk signatures silently ignored.
            return S3AuthResult.Refused(mode, S3AuthVerdict.StreamingPayloadUnsupported, 501, "NotImplemented",
                "The oracle does not accept aws-chunked (STREAMING-*) payloads.", contentSha);
        }

        var signedHeaders = signedHeaderList.Split(';');
        var unsigned = UnsignedAmzHeader(request, signedHeaders);
        if (!signedHeaders.Contains(HostHeader) || unsigned is not null)
        {
            return S3AuthResult.Refused(mode, S3AuthVerdict.UnsignedAmzHeader, 403, "AccessDenied",
                $"There were headers present in the request which were not signed: {unsigned ?? HostHeader}", contentSha);
        }

        var canonicalHeaders = S3SigV4.CanonicalHeaders(signedHeaders, request.Header);
        var expected = canonicalHeaders is null
            ? null
            : Sign(secret, scopeDate, amzDate, request.Method, request.RawPath, S3SigV4.CanonicalQuery(request.Query), canonicalHeaders, signedHeaderList, contentSha);
        if (expected is null || !S3SigV4.SignaturesEqual(expected, signature))
        {
            return S3AuthResult.Refused(mode, S3AuthVerdict.SignatureMismatch, 403, "SignatureDoesNotMatch",
                "The request signature we calculated does not match the signature you provided.", contentSha);
        }

        if (!string.Equals(contentSha, S3SigV4.UnsignedPayload, StringComparison.Ordinal)
            && !string.Equals(contentSha, request.BodySha256, StringComparison.OrdinalIgnoreCase))
        {
            return S3AuthResult.Refused(mode, S3AuthVerdict.PayloadHashMismatch, 400, "XAmzContentSHA256Mismatch",
                "The provided 'x-amz-content-sha256' header does not match what was computed.", contentSha);
        }

        return S3AuthResult.Verified(mode, contentSha);
    }

    private S3AuthResult VerifyQuery(S3SignedRequest request)
    {
        const S3AuthMode mode = S3AuthMode.Presigned;
        const string code = "AuthorizationQueryParametersError";
        if (!string.Equals(request.QueryValue(QueryAlgorithm), S3SigV4.Algorithm, StringComparison.Ordinal))
        {
            return Malformed(mode, code, "X-Amz-Algorithm only supports \"AWS4-HMAC-SHA256\".", null);
        }

        var credential = request.QueryValue(QueryCredential);
        var amzDate = request.QueryValue(QueryDate);
        var expiresText = request.QueryValue(QueryExpires);
        var signedHeaderList = request.QueryValue(QuerySignedHeaders);
        var signature = request.QueryValue(QuerySignature);
        if (credential is null || amzDate is null || expiresText is null || signedHeaderList is null || signature is null)
        {
            return Malformed(mode, code, "Query-string authentication requires X-Amz-Credential, X-Amz-Date, X-Amz-Expires, X-Amz-SignedHeaders and X-Amz-Signature.", null);
        }

        if (!int.TryParse(expiresText, NumberStyles.None, CultureInfo.InvariantCulture, out var expires) || expires is < 1 or > MaxPresignSeconds)
        {
            return Malformed(mode, code, "X-Amz-Expires must be between 1 and 604800 seconds.", null);
        }

        if (!TryParseCredential(credential, out var accessKey, out var scopeDate, out var scopeRegion, out var service, out var terminator))
        {
            return Malformed(mode, code, "X-Amz-Credential is not <key>/<date>/<region>/<service>/aws4_request.", null);
        }

        if (!_secrets.TryGetValue(accessKey, out var secret))
        {
            return S3AuthResult.Refused(mode, S3AuthVerdict.UnknownAccessKey, 403, "AccessDenied",
                "The AWS Access Key Id you provided does not exist in our records.");
        }

        if (!string.Equals(scopeRegion, _region, StringComparison.Ordinal))
        {
            return S3AuthResult.Refused(mode, S3AuthVerdict.WrongRegion, 400, code,
                $"The region '{scopeRegion}' is wrong; expecting '{_region}'.");
        }

        if (!string.Equals(service, S3SigV4.Service, StringComparison.Ordinal) || !string.Equals(terminator, S3SigV4.Terminator, StringComparison.Ordinal))
        {
            return Malformed(mode, code, "The credential scope must name the s3 service and aws4_request.", null);
        }

        if (!S3SigV4.TryParseAmzDate(amzDate, out var signedAt) || !amzDate.StartsWith(scopeDate, StringComparison.Ordinal))
        {
            return Malformed(mode, code, "X-Amz-Date is malformed or disagrees with the credential scope date.", null);
        }

        var signedHeaders = signedHeaderList.Split(';');
        var unsigned = UnsignedAmzHeader(request, signedHeaders);
        if (!signedHeaders.Contains(HostHeader) || unsigned is not null)
        {
            return S3AuthResult.Refused(mode, S3AuthVerdict.UnsignedAmzHeader, 403, "AccessDenied",
                $"There were headers present in the request which were not signed: {unsigned ?? HostHeader}");
        }

        var canonicalHeaders = S3SigV4.CanonicalHeaders(signedHeaders, request.Header);
        var payload = signedHeaders.Contains(AmzContentSha256) ? request.Header(AmzContentSha256)! : S3SigV4.UnsignedPayload;
        var expected = canonicalHeaders is null
            ? null
            : Sign(secret, scopeDate, amzDate, request.Method, request.RawPath, S3SigV4.CanonicalQuery(request.Query, exclude: QuerySignature), canonicalHeaders, signedHeaderList, payload);
        if (expected is null || !S3SigV4.SignaturesEqual(expected, signature))
        {
            return S3AuthResult.Refused(mode, S3AuthVerdict.SignatureMismatch, 403, "SignatureDoesNotMatch",
                "The request signature we calculated does not match the signature you provided.");
        }

        // Expiry is judged only for an authentic URL, as S3 does: a forged URL is a signature failure, not an old one.
        if (_clock() > signedAt.AddSeconds(expires))
        {
            return S3AuthResult.Refused(mode, S3AuthVerdict.Expired, 403, "AccessDenied", "Request has expired");
        }

        return S3AuthResult.Verified(mode, null);
    }

    private string Sign(
        string secret,
        string scopeDate,
        string amzDate,
        string method,
        string rawPath,
        string canonicalQuery,
        string canonicalHeaders,
        string signedHeaderList,
        string payloadHash)
    {
        var canonicalRequest = S3SigV4.CanonicalRequest(
            method,
            S3SigV4.CanonicalUri(rawPath),
            canonicalQuery,
            canonicalHeaders,
            signedHeaderList,
            payloadHash);
        var scope = S3SigV4.Scope(scopeDate, _region, S3SigV4.Service);
        var stringToSign = S3SigV4.StringToSign(amzDate, scope, canonicalRequest);
        return S3SigV4.Signature(S3SigV4.SigningKey(secret, scopeDate, _region, S3SigV4.Service), stringToSign);
    }

    private static string? UnsignedAmzHeader(S3SignedRequest request, string[] signedHeaders)
    {
        foreach (var name in request.Headers.Keys)
        {
            var lower = name.ToLowerInvariant();
            if (lower.StartsWith(AmzHeaderPrefix, StringComparison.Ordinal) && !signedHeaders.Contains(lower))
            {
                return lower;
            }
        }

        return null;
    }

    private static S3AuthResult Malformed(S3AuthMode mode, string code, string message, string? contentSha)
        => S3AuthResult.Refused(mode, S3AuthVerdict.MalformedAuthorization, 400, code, message, contentSha);

    private static Dictionary<string, string> ParseAuthorizationFields(string text)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = part.IndexOf('=');
            if (separator > 0) fields[part[..separator]] = part[(separator + 1)..];
        }

        return fields;
    }

    private static bool TryParseCredential(
        string credential,
        out string accessKey,
        out string scopeDate,
        out string region,
        out string service,
        out string terminator)
    {
        var parts = credential.Split('/');
        if (parts.Length != 5 || parts.Any(static part => part.Length == 0))
        {
            accessKey = scopeDate = region = service = terminator = "";
            return false;
        }

        (accessKey, scopeDate, region, service, terminator) = (parts[0], parts[1], parts[2], parts[3], parts[4]);
        return true;
    }
}
