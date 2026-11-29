using Koan.Data.Connector.DynamoDb.Infrastructure;

namespace Koan.Data.Connector.DynamoDb;

/// <summary>
/// The one tolerant reader for DynamoDB connection values, shared by the factory (route resolution), the
/// setup probe, and the emulator adoption path so they accept exactly the same strings:
/// <list type="bullet">
/// <item><c>auto</c> or blank — nothing configured (<see cref="IsAutomatic"/>);</item>
/// <item>a bare absolute <c>http(s)</c> URL — an endpoint only;</item>
/// <item>the shared key/value form <c>Endpoint=..;AccessKey=..;SecretKey=..;Region=..;CaCertificatePath=..</c>,
/// keys case-insensitive, any subset (for example <c>Region=eu-west-1</c> alone for real AWS).</item>
/// </list>
/// Rejections name the offending key or position, never a value, so a secret never reaches an error message.
/// </summary>
internal sealed record DynamoDbConnection(
    string? Endpoint,
    string? AccessKey,
    string? SecretKey,
    string? Region,
    string? CaCertificatePath)
{
    private static readonly string[] Keys =
    [
        Constants.ConnectionKeys.Endpoint,
        Constants.ConnectionKeys.AccessKey,
        Constants.ConnectionKeys.SecretKey,
        Constants.ConnectionKeys.Region,
        Constants.ConnectionKeys.CaCertificatePath
    ];

    public static DynamoDbConnection Empty { get; } = new(null, null, null, null, null);

    public bool IsAutomatic =>
        Endpoint is null && AccessKey is null && SecretKey is null && Region is null && CaCertificatePath is null;

    public bool HasCredentials => AccessKey is not null && SecretKey is not null;

    public static bool IsAutomaticValue(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        string.Equals(value.Trim(), Constants.Auto, StringComparison.OrdinalIgnoreCase);

    /// <summary>Validated construction from separate values (typed options, a discovered emulator).</summary>
    public static DynamoDbConnection Create(
        string? endpoint,
        string? accessKey,
        string? secretKey,
        string? region,
        string? caCertificatePath)
    {
        var connection = new DynamoDbConnection(
            // A blank endpoint (an empty environment placeholder) is "not configured", exactly like the other fields.
            Clean(endpoint) is { } cleaned ? NormalizeEndpoint(cleaned) : null,
            Clean(accessKey),
            Clean(secretKey),
            Clean(region),
            Clean(caCertificatePath));
        DemandPairedCredentials(connection);
        return connection;
    }

    public static DynamoDbConnection Parse(string? value)
    {
        if (IsAutomaticValue(value)) return Empty;
        var text = value!.Trim();

        if (text.IndexOf(Constants.ConnectionKeys.ValueSeparator) < 0)
        {
            return Create(text, null, null, null, null);
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var segments = text.Split(Constants.ConnectionKeys.PairSeparator,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var index = 0; index < segments.Length; index++)
        {
            var segment = segments[index];
            var separator = segment.IndexOf(Constants.ConnectionKeys.ValueSeparator);
            if (separator <= 0)
                throw new ArgumentException(
                    $"DynamoDB connection string segment {index + 1} is not 'Key=Value'. " +
                    $"Expected keys: {string.Join(", ", Keys)}.", nameof(value));

            var key = segment[..separator].Trim();
            if (!Array.Exists(Keys, known => string.Equals(known, key, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(
                    $"DynamoDB connection string key '{key}' is not recognized. Expected keys: {string.Join(", ", Keys)}.",
                    nameof(value));

            values[key] = segment[(separator + 1)..].Trim();
        }

        return Create(
            Value(values, Constants.ConnectionKeys.Endpoint),
            Value(values, Constants.ConnectionKeys.AccessKey),
            Value(values, Constants.ConnectionKeys.SecretKey),
            Value(values, Constants.ConnectionKeys.Region),
            Value(values, Constants.ConnectionKeys.CaCertificatePath));
    }

    /// <summary>This connection, with every value it leaves unset taken from <paramref name="fallback"/>.</summary>
    public DynamoDbConnection Over(DynamoDbConnection fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        // Credentials travel as a pair: a connection that names its own keys never borrows half of another's.
        var credentials = HasCredentials ? this : fallback;
        var merged = new DynamoDbConnection(
            Endpoint ?? fallback.Endpoint,
            credentials.AccessKey,
            credentials.SecretKey,
            Region ?? fallback.Region,
            CaCertificatePath ?? fallback.CaCertificatePath);
        DemandPairedCredentials(merged);
        return merged;
    }

    /// <summary>Endpoint (or region) and nothing secret; safe for facts, logs, and store identity.</summary>
    public string Placement => Endpoint is not null
        ? Endpoint.ToLowerInvariant()
        : $"aws:{(Region ?? Constants.Origins.SdkDefaultChain).ToLowerInvariant()}";

    public override string ToString() =>
        $"DynamoDbConnection {{ {Placement}, credentials {(HasCredentials ? "explicit (redacted)" : "sdk-chain")} }}";

    private static string NormalizeEndpoint(string endpoint)
    {
        var trimmed = endpoint.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new ArgumentException(
                "The DynamoDB endpoint must be an absolute http(s) URL, for example https://127.0.0.1:9297.",
                nameof(endpoint));
        }

        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    private static void DemandPairedCredentials(DynamoDbConnection connection)
    {
        if ((connection.AccessKey is null) != (connection.SecretKey is null))
            throw new ArgumentException(
                "DynamoDB AccessKey and SecretKey must be configured together; configure both, or neither to use the AWS SDK credential chain.");
    }

    private static string? Value(Dictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var value) ? Clean(value) : null;

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
