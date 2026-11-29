using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Koan.Testing.Containers;

/// <summary>
/// Pure, Docker-free parts of the AWS Emulator container fixture: the documented Dockerfile (AWS publishes no
/// prebuilt image), the shared-credentials parser, and the connection-string format shared by the fixture and the
/// DynamoDb and S3 connector tests:
/// <c>Endpoint=https://127.0.0.1:&lt;port&gt;;AccessKey=&lt;id&gt;;SecretKey=&lt;secret&gt;;Region=us-east-1;CaCertificatePath=&lt;host path&gt;</c>.
/// Public so the hermetic specs can reach them (the package grants no internals access).
/// </summary>
public static class AwsEmulatorImage
{
    /// <summary>Deterministic local image name; Docker layer caching makes rebuilds cheap.</summary>
    public const string Name = "koan-testing/aws-emulator:lts";

    /// <summary>Port the emulator listens on inside the container (its documented default).</summary>
    public const int ContainerPort = 9297;

    /// <summary>The emulator writes this stdout line once it is ready; the fixture waits on it, never on a health status.</summary>
    public const string ReadyMessage = "emulator server information";

    /// <summary>Seconds without traffic after which a leaked emulator container stops itself.</summary>
    public const int IdleTimeoutSeconds = 1800;

    public const string DefaultRegion = "us-east-1";

    /// <summary>Name of the cross-process lock file serializing the image build.</summary>
    public const string BuildLockFileName = "koan-aws-emulator-build.lock";

    /// <summary>Upper bound for one image build (including the RPM download) and for waiting on another build.</summary>
    public static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(15);

    /// <summary>Human-readable shape of the shared connection string, for diagnostics.</summary>
    public const string ConnectionStringFormat =
        "Endpoint=<url>;AccessKey=<id>;SecretKey=<secret>;Region=<region>;CaCertificatePath=<path>";

    public const string ContainerHome = "/home/emulator";
    public const string CredentialsFileName = "emulator_credentials";
    public const string CaFileName = "ca.pem";

    public const string EndpointKey = "Endpoint";
    public const string AccessKeyKey = "AccessKey";
    public const string SecretKeyKey = "SecretKey";
    public const string RegionKey = "Region";
    public const string CaCertificatePathKey = "CaCertificatePath";

    private const string X64Package = "aws-emulator-x86_64.rpm";
    private const string Arm64Package = "aws-emulator-aarch64.rpm";
    private const string AccessKeyIdName = "aws_access_key_id";
    private const string SecretAccessKeyName = "aws_secret_access_key";
    private const string DefaultSection = "default";

    /// <summary>Container path of a file the emulator writes for the given port.</summary>
    public static string ContainerFile(string fileName, int port = ContainerPort)
        => $"{ContainerHome}/.aws/emulator/{port.ToString(CultureInfo.InvariantCulture)}/{fileName}";

    /// <summary>The documented Dockerfile, choosing the RPM for the given architecture.</summary>
    public static string Dockerfile(Architecture architecture)
    {
        var package = architecture switch
        {
            Architecture.X64 => X64Package,
            Architecture.Arm64 => Arm64Package,
            _ => throw new PlatformNotSupportedException(
                $"The AWS Emulator is published for x86_64 and aarch64 only; {architecture} is not supported."),
        };
        var builder = new StringBuilder();
        builder.Append("FROM public.ecr.aws/amazonlinux/amazonlinux:2023-minimal\n");
        builder.Append($"ADD https://downloads.aws.com/aws-emulator/packages/aws-emulator/LTS/latest/{package} /tmp/aws-emulator.rpm\n");
        builder.Append($"RUN rpm -i /tmp/aws-emulator.rpm && rm /tmp/aws-emulator.rpm && mkdir -p {ContainerHome} && chown 1000 {ContainerHome}\n");
        builder.Append("USER 1000\n");
        builder.Append($"ENV HOME={ContainerHome} EMULATOR_BIND_ADDRESS=0.0.0.0\n");
        builder.Append("ENTRYPOINT [\"aws-emulator\"]\n");
        return builder.ToString();
    }

    /// <summary>The Dockerfile for the machine running the tests.</summary>
    public static string Dockerfile() => Dockerfile(RuntimeInformation.OSArchitecture);

    /// <summary>
    /// Reads access key id and secret from AWS shared-credentials text (the emulator's
    /// <c>emulator_credentials</c>): the <c>[default]</c> section is required, the emulator writes no other.
    /// </summary>
    public static bool TryParseCredentials(string? text, out string accessKey, out string secretKey)
    {
        accessKey = string.Empty;
        secretKey = string.Empty;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? current = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                var name = line[1..^1].Trim();
                if (!sections.TryGetValue(name, out current))
                {
                    current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    sections[name] = current;
                }

                continue;
            }

            var separator = line.IndexOf('=');
            if (current is null || separator <= 0) continue;
            current[line[..separator].Trim()] = line[(separator + 1)..].Trim();
        }

        if (!sections.TryGetValue(DefaultSection, out var chosen)) return false;
        if (!chosen.TryGetValue(AccessKeyIdName, out var id) || string.IsNullOrWhiteSpace(id)) return false;
        if (!chosen.TryGetValue(SecretAccessKeyName, out var secret) || string.IsNullOrWhiteSpace(secret)) return false;
        accessKey = id;
        secretKey = secret;
        return true;
    }

    /// <summary>Composes the shared emulator connection string.</summary>
    public static string ComposeConnectionString(
        string endpoint, string accessKey, string secretKey, string region, string caCertificatePath)
        => $"{EndpointKey}={endpoint};{AccessKeyKey}={accessKey};{SecretKeyKey}={secretKey};"
           + $"{RegionKey}={region};{CaCertificatePathKey}={caCertificatePath}";

    /// <summary>Parses the shared emulator connection string; false when any of its five keys is missing or empty.</summary>
    public static bool TryParseConnectionString(string? connectionString, out AwsEmulatorConnection connection)
        => TryParseConnectionString(connectionString, out connection, out _);

    /// <summary>
    /// Parses the shared emulator connection string. All five keys are required (the emulator is HTTPS-only and
    /// .NET cannot trust its per-run CA without <c>CaCertificatePath</c>); on failure <paramref name="missingKey"/>
    /// names the first absent key. Values are never echoed.
    /// </summary>
    public static bool TryParseConnectionString(string? connectionString, out AwsEmulatorConnection connection, out string missingKey)
    {
        connection = AwsEmulatorConnection.Empty;
        missingKey = EndpointKey;
        if (string.IsNullOrWhiteSpace(connectionString)) return false;

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0) continue;
            values[part[..separator].Trim()] = part[(separator + 1)..].Trim();
        }

        if (!Require(values, EndpointKey, out var endpoint, out missingKey)) return false;
        if (!Require(values, AccessKeyKey, out var accessKey, out missingKey)) return false;
        if (!Require(values, SecretKeyKey, out var secretKey, out missingKey)) return false;
        if (!Require(values, RegionKey, out var region, out missingKey)) return false;
        if (!Require(values, CaCertificatePathKey, out var ca, out missingKey)) return false;

        connection = new AwsEmulatorConnection(endpoint, accessKey, secretKey, region, ca);
        missingKey = string.Empty;
        return true;
    }

    private static bool Require(Dictionary<string, string> values, string key, out string value, out string missingKey)
    {
        missingKey = key;
        if (values.TryGetValue(key, out var found) && found.Length > 0)
        {
            value = found;
            return true;
        }

        value = string.Empty;
        return false;
    }
}
