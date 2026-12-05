namespace Koan.Aws.Shared;

/// <summary>
/// Tolerant parser and value object for AWS connector endpoints and routes (<c>auto</c>, a bare http(s) URL, or the
/// shared <c>Endpoint=..;AccessKey=..;SecretKey=..;Region=..;CaCertificatePath=..</c> form). Rejections name the
/// offending key or position, never a value, so a secret never reaches an error message.
/// </summary>
internal sealed record AwsRoute(
    string? Endpoint,
    string? AccessKey,
    string? SecretKey,
    string? Region,
    string? CaCertificatePath)
{
    internal const string Auto = "auto";
    private const string SdkDefaultChainOrigin = "sdk-default-chain";
    private const string EndpointKey = "Endpoint";
    private const string AccessKeyKey = "AccessKey";
    private const string SecretKeyKey = "SecretKey";
    private const string RegionKey = "Region";
    private const string CaCertificatePathKey = "CaCertificatePath";
    private const char PairSeparator = ';';
    private const char ValueSeparator = '=';

    private static readonly string[] Keys =
    [
        EndpointKey,
        AccessKeyKey,
        SecretKeyKey,
        RegionKey,
        CaCertificatePathKey
    ];

    public static AwsRoute Empty { get; } = new(null, null, null, null, null);

    public bool IsAutomatic =>
        Endpoint is null && AccessKey is null && SecretKey is null && Region is null && CaCertificatePath is null;

    public bool HasCredentials => AccessKey is not null && SecretKey is not null;

    public static bool IsAutomaticValue(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        string.Equals(value.Trim(), Auto, StringComparison.OrdinalIgnoreCase);

    /// <summary>Validated construction from separate values (typed options, a discovered emulator).</summary>
    public static AwsRoute Create(
        string? endpoint,
        string? accessKey,
        string? secretKey,
        string? region,
        string? caCertificatePath)
    {
        var route = new AwsRoute(
            Clean(endpoint) is { } cleaned ? NormalizeEndpoint(cleaned) : null,
            Clean(accessKey),
            Clean(secretKey),
            Clean(region),
            Clean(caCertificatePath));
        DemandPairedCredentials(route);
        return route;
    }

    public static AwsRoute Parse(string? value)
    {
        if (IsAutomaticValue(value)) return Empty;
        var text = value!.Trim();

        if (text.IndexOf(ValueSeparator) < 0)
            return Create(text, null, null, null, null);

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var segments = text.Split(PairSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var index = 0; index < segments.Length; index++)
        {
            var segment = segments[index];
            var separator = segment.IndexOf(ValueSeparator);
            if (separator <= 0)
                throw new ArgumentException(
                    $"AWS connection string segment {index + 1} is not 'Key=Value'. Expected keys: {string.Join(", ", Keys)}.",
                    nameof(value));

            var key = segment[..separator].Trim();
            if (!Array.Exists(Keys, known => string.Equals(known, key, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(
                    $"AWS connection string key '{key}' is not recognized. Expected keys: {string.Join(", ", Keys)}.",
                    nameof(value));

            values[key] = segment[(separator + 1)..].Trim();
        }

        return Create(
            Value(values, EndpointKey),
            Value(values, AccessKeyKey),
            Value(values, SecretKeyKey),
            Value(values, RegionKey),
            Value(values, CaCertificatePathKey));
    }

    /// <summary>This route, with every value it leaves unset taken from <paramref name="fallback"/>.</summary>
    public AwsRoute Over(AwsRoute fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        var credentials = HasCredentials ? this : fallback;
        var merged = new AwsRoute(
            Endpoint ?? fallback.Endpoint,
            credentials.AccessKey,
            credentials.SecretKey,
            Region ?? fallback.Region,
            CaCertificatePath ?? fallback.CaCertificatePath);
        DemandPairedCredentials(merged);
        return merged;
    }

    /// <summary>Endpoint (or region) and nothing secret; safe for node routes, facts, logs, and store identity.</summary>
    public string Placement => Endpoint is not null
        ? Endpoint.ToLowerInvariant()
        : $"aws:{(Region ?? SdkDefaultChainOrigin).ToLowerInvariant()}";

    public override string ToString() =>
        $"AwsRoute {{ {Placement}, credentials {(HasCredentials ? "explicit (redacted)" : "sdk-chain")} }}";

    private static string NormalizeEndpoint(string endpoint)
    {
        var trimmed = endpoint.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new ArgumentException(
                "The AWS endpoint must be an absolute http(s) URL, for example https://127.0.0.1:9297.",
                nameof(endpoint));
        }

        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    private static void DemandPairedCredentials(AwsRoute route)
    {
        if ((route.AccessKey is null) != (route.SecretKey is null))
            throw new ArgumentException(
                "AWS AccessKey and SecretKey must be configured together; configure both, or neither to use the AWS SDK credential chain.");
    }

    private static string? Value(Dictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) ? Clean(value) : null;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
