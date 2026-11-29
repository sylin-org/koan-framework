using System.Globalization;

namespace Koan.Aws.Shared;

/// <summary>
/// One running AWS Emulator, as described by the files it writes under <c>~/.aws/emulator/&lt;port&gt;/</c>
/// (STOR-0013). The keys are per-run and stop working when the emulator stops.
/// </summary>
internal sealed record AwsEmulatorEndpoint(
    Uri EndpointUrl,
    int Port,
    string? AccessKey,
    string? SecretKey,
    string? CaCertificatePath,
    string Region,
    string Directory)
{
    /// <summary>Provenance-safe description: endpoint and port only, never a key.</summary>
    public string Redacted => $"aws-emulator {EndpointUrl.GetLeftPart(UriPartial.Authority)} (keys redacted)";
}

/// <summary>
/// Source-shared (linked, internal) reader for the AWS Emulator's local files. It only reads what the
/// emulator wrote; whether a connector may adopt the result is the connector's own gated decision.
/// </summary>
internal static class AwsEmulatorDiscovery
{
    public const string DefaultRegion = "us-east-1";
    public const string ConfigFile = "config";
    public const string CredentialsFile = "emulator_credentials";
    public const string CaFile = "ca.pem";

    /// <summary>
    /// Environment variables that name an AWS identity or endpoint. Any of them being set means the
    /// operator has already said where AWS is, so emulator discovery must not run.
    /// </summary>
    public static readonly string[] ExplicitAwsEnvironment =
    [
        "AWS_ENDPOINT_URL",
        "AWS_ENDPOINT_URL_S3",
        "AWS_ENDPOINT_URL_DYNAMODB",
        "AWS_ACCESS_KEY_ID",
        "AWS_SECRET_ACCESS_KEY",
        "AWS_SESSION_TOKEN",
        "AWS_PROFILE",
        "AWS_WEB_IDENTITY_TOKEN_FILE",
        "AWS_CONTAINER_CREDENTIALS_RELATIVE_URI",
        "AWS_CONTAINER_CREDENTIALS_FULL_URI"
    ];

    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".aws", "emulator");

    /// <summary>The first explicit AWS environment variable that is set, or null.</summary>
    public static string? ExplicitAwsEnvironmentVariable(Func<string, string?>? read = null)
    {
        read ??= Environment.GetEnvironmentVariable;
        foreach (var name in ExplicitAwsEnvironment)
        {
            if (!string.IsNullOrWhiteSpace(read(name))) return name;
        }

        return null;
    }

    /// <summary>The running emulator on the lowest port, or null when none has left its files.</summary>
    public static AwsEmulatorEndpoint? Discover(string? root = null)
    {
        var all = DiscoverAll(root);
        return all.Count == 0 ? null : all[0];
    }

    /// <summary>Every emulator directory that carries a readable <c>config</c>, ordered by port.</summary>
    public static IReadOnlyList<AwsEmulatorEndpoint> DiscoverAll(string? root = null)
    {
        root ??= DefaultRoot;
        var found = new List<AwsEmulatorEndpoint>();
        string[] directories;
        try
        {
            if (!System.IO.Directory.Exists(root)) return found;
            directories = System.IO.Directory.GetDirectories(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return found;
        }

        foreach (var directory in directories)
        {
            if (!int.TryParse(Path.GetFileName(directory), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
                || port is <= 0 or > 65535)
            {
                continue;
            }

            var endpoint = Read(directory, port);
            if (endpoint is not null) found.Add(endpoint);
        }

        found.Sort(static (left, right) => left.Port.CompareTo(right.Port));
        return found;
    }

    private static AwsEmulatorEndpoint? Read(string directory, int port)
    {
        try
        {
            var configPath = Path.Combine(directory, ConfigFile);
            if (!File.Exists(configPath)) return null;

            var config = ReadIni(configPath);
            var region = config.GetValueOrDefault("region") is { Length: > 0 } declared ? declared : DefaultRegion;

            // The emulator writes its port into the directory name and into endpoint_url. Under Docker the
            // config's paths are container paths, but the port is the host's, so the URL is rebuilt on
            // loopback rather than trusted verbatim: a bind address of 0.0.0.0 is not a connect address.
            var scheme = Uri.UriSchemeHttps;
            if (config.GetValueOrDefault("endpoint_url") is { Length: > 0 } declaredUrl
                && Uri.TryCreate(declaredUrl, UriKind.Absolute, out var parsed))
            {
                scheme = parsed.Scheme;
            }

            var endpointUrl = new Uri($"{scheme}://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}");

            string? accessKey = null;
            string? secretKey = null;
            var credentialsPath = Path.Combine(directory, CredentialsFile);
            if (File.Exists(credentialsPath))
            {
                var credentials = ReadIni(credentialsPath);
                accessKey = credentials.GetValueOrDefault("aws_access_key_id");
                secretKey = credentials.GetValueOrDefault("aws_secret_access_key");
            }

            // Always the sibling file: config's ca_bundle is a container path when the emulator runs in Docker.
            var caPath = Path.Combine(directory, CaFile);
            return new AwsEmulatorEndpoint(
                endpointUrl,
                port,
                string.IsNullOrWhiteSpace(accessKey) ? null : accessKey,
                string.IsNullOrWhiteSpace(secretKey) ? null : secretKey,
                File.Exists(caPath) ? caPath : null,
                region,
                directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A directory mid-write or mid-delete is an emulator that is not ready, not a failure.
            return null;
        }
    }

    /// <summary>
    /// Flattens an AWS shared config/credentials file to its keys. The emulator writes one
    /// <c>[default]</c> profile, so section names carry no information here; nested <c>s3 =</c> blocks
    /// are indented continuation lines and are skipped.
    /// </summary>
    private static Dictionary<string, string> ReadIni(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in File.ReadAllLines(path))
        {
            if (raw.Length == 0 || char.IsWhiteSpace(raw[0])) continue;
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';' or '[') continue;

            var separator = line.IndexOf('=');
            if (separator <= 0) continue;
            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (key.Length > 0 && value.Length > 0) values.TryAdd(key, value);
        }

        return values;
    }
}
