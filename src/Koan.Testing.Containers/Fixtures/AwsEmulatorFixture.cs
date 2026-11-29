using System.Globalization;
using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;

namespace Koan.Testing.Containers;

/// <summary>
/// STOR-0013 AWS Emulator container fixture. AWS publishes no prebuilt image, so the fixture builds one at start from
/// the documented Dockerfile (<see cref="AwsEmulatorImage"/>; the first run downloads the AWS RPM, later runs hit the
/// Docker layer cache) and runs it with telemetry off and an idle timeout. The emulator serves HTTPS only and
/// generates per-run keys and a per-run CA, so after the ready log line the fixture reads
/// <c>emulator_credentials</c> and <c>ca.pem</c> out of the container, writes the CA to a host temp file, and exposes
/// the shared connection string
/// <c>Endpoint=https://127.0.0.1:&lt;port&gt;;AccessKey=..;SecretKey=..;Region=us-east-1;CaCertificatePath=..</c>.
/// The <c>Koan_AWSEMULATOR__CONNECTION_STRING</c> override lane populates the same properties by parsing that string.
/// Fail-closed like every sibling: a missing Docker daemon is a test failure, never a skip. The emulator is roughly
/// two-thirds S3/DynamoDB complete, so a failure may be an emulator gap; do not paper over one.
/// </summary>
public sealed class AwsEmulatorFixture : KoanContainerFixture
{
    private const string DockerfileName = "Dockerfile";
    private const string LoopbackHost = "127.0.0.1";
    private const int FileReadAttempts = 10;
    private static readonly TimeSpan FileReadDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan BuildLockPoll = TimeSpan.FromSeconds(1);

    private IContainer? _container;
    private string? _buildDirectory;
    private string? _caFile;
    private string _parsedFrom = string.Empty;
    private AwsEmulatorConnection _parsed = AwsEmulatorConnection.Empty;

    public override string Engine => "awsemulator";
    protected override string Adapter => "dynamodb";

    /// <summary>The emulator endpoint, e.g. <c>https://127.0.0.1:54321</c>.</summary>
    public string EndpointUrl => Connection.Endpoint;

    /// <summary>The per-run access key id (<c>EMULATOR</c> plus 12 hex characters).</summary>
    public string AccessKey => Connection.AccessKey;

    /// <summary>The per-run secret key.</summary>
    public string SecretKey => Connection.SecretKey;

    public string Region => Connection.Region;

    /// <summary>Host path of the file holding the emulator's CA certificate (PEM).</summary>
    public string CaCertificatePath => Connection.CaCertificatePath;

    private AwsEmulatorConnection Connection
    {
        get
        {
            if (!string.Equals(_parsedFrom, ConnectionString, StringComparison.Ordinal))
            {
                _parsed = ConnectionString.Length == 0 ? AwsEmulatorConnection.Empty : ParseOrThrow(ConnectionString);
                _parsedFrom = ConnectionString;
            }

            return _parsed;
        }
    }

    // A malformed override (or container output) must stay a failed test with a diagnostic naming the key,
    // never an empty endpoint that fails later as an opaque URI or TLS error. Values are never echoed.
    private static AwsEmulatorConnection ParseOrThrow(string connectionString)
    {
        if (!AwsEmulatorImage.TryParseConnectionString(connectionString, out var parsed, out var missingKey))
        {
            throw new InvalidOperationException(
                $"The AWS emulator connection string is missing a value for '{missingKey}'. "
                + $"Expected {AwsEmulatorImage.ConnectionStringFormat}.");
        }

        if (!File.Exists(parsed.CaCertificatePath))
        {
            throw new InvalidOperationException(
                $"The AWS emulator '{AwsEmulatorImage.CaCertificatePathKey}' does not point at an existing file.");
        }

        return parsed;
    }

    private static async Task BuildImage(string buildDirectory)
    {
        // The tag is fixed and parallel test projects (S3 and DynamoDb lanes) each start this fixture, so serialize
        // the build across processes with an exclusive lock file. FileStream is async-safe, unlike a named Mutex.
        using var timeout = new CancellationTokenSource(AwsEmulatorImage.BuildTimeout);
        var lockPath = Path.Combine(Path.GetTempPath(), AwsEmulatorImage.BuildLockFileName);
        FileStream? held = null;
        while (held is null)
        {
            try
            {
                held = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                await Task.Delay(BuildLockPoll, timeout.Token).ConfigureAwait(false);
            }
        }

        try
        {
            // Cached image is kept (WithDeleteIfExists(false)): it is NOT refreshed while the tag exists.
            // `docker rmi` the tag to pick up a newer LTS emulator.
            var image = new ImageFromDockerfileBuilder()
                .WithName(AwsEmulatorImage.Name)
                .WithDockerfileDirectory(buildDirectory)
                .WithDockerfile(DockerfileName)
                .WithDeleteIfExists(false)
                .Build();
            await image.CreateAsync(timeout.Token).ConfigureAwait(false);
        }
        finally
        {
            await held.DisposeAsync().ConfigureAwait(false);
        }
    }

    protected override async Task<string> StartContainerAsync()
    {
        _buildDirectory = Path.Combine(Path.GetTempPath(), "koan-aws-emulator-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_buildDirectory);
        await File.WriteAllTextAsync(
            Path.Combine(_buildDirectory, DockerfileName),
            AwsEmulatorImage.Dockerfile(),
            new UTF8Encoding(false)).ConfigureAwait(false);

        await BuildImage(_buildDirectory).ConfigureAwait(false);

        _container = new ContainerBuilder(AwsEmulatorImage.Name)
            .WithCommand(
                "-p", AwsEmulatorImage.ContainerPort.ToString(CultureInfo.InvariantCulture),
                "-t", "off",
                "--idle-timeout", AwsEmulatorImage.IdleTimeoutSeconds.ToString(CultureInfo.InvariantCulture))
            .WithPortBinding(AwsEmulatorImage.ContainerPort, true)
            // Readiness is the emulator's own stdout line, never a health status (the image has no HEALTHCHECK).
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged(AwsEmulatorImage.ReadyMessage))
            .Build();
        await _container.StartAsync().ConfigureAwait(false);

        var credentials = Encoding.UTF8.GetString(await ReadContainerFile(AwsEmulatorImage.CredentialsFileName).ConfigureAwait(false));
        if (!AwsEmulatorImage.TryParseCredentials(credentials, out var accessKey, out var secretKey))
        {
            throw new InvalidOperationException(
                $"The AWS emulator wrote no readable [default] key pair to {AwsEmulatorImage.ContainerFile(AwsEmulatorImage.CredentialsFileName)}.");
        }

        var ca = await ReadContainerFile(AwsEmulatorImage.CaFileName).ConfigureAwait(false);
        _caFile = Path.Combine(Path.GetTempPath(), "koan-aws-emulator-ca-" + Guid.NewGuid().ToString("N") + ".pem");
        await File.WriteAllBytesAsync(_caFile, ca).ConfigureAwait(false);

        var port = _container.GetMappedPublicPort(AwsEmulatorImage.ContainerPort);
        var endpoint = $"https://{LoopbackHost}:{port.ToString(CultureInfo.InvariantCulture)}";
        var composed = AwsEmulatorImage.ComposeConnectionString(endpoint, accessKey, secretKey, AwsEmulatorImage.DefaultRegion, _caFile);
        ParseOrThrow(composed); // the container lane passes the same validator as the override lane
        return composed;
    }

    private async Task<byte[]> ReadContainerFile(string fileName)
    {
        var path = AwsEmulatorImage.ContainerFile(fileName);
        Exception? last = null;
        for (var attempt = 0; attempt < FileReadAttempts; attempt++)
        {
            try
            {
                var bytes = await _container!.ReadFileAsync(path).ConfigureAwait(false);
                if (bytes.Length > 0) return bytes;
            }
            catch (Exception ex)
            {
                last = ex;
            }

            await Task.Delay(FileReadDelay).ConfigureAwait(false);
        }

        throw new InvalidOperationException($"The AWS emulator did not provide {path} after it reported ready.", last);
    }

    protected override async ValueTask StopContainerAsync()
    {
        try
        {
            if (_container is not null) await _container.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            TryDelete(() => { if (_caFile is not null) File.Delete(_caFile); });
            TryDelete(() => { if (_buildDirectory is not null) Directory.Delete(_buildDirectory, true); });
        }
    }

    private static void TryDelete(Action delete)
    {
        try
        {
            delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a temp file we could not remove is not a test failure.
        }
    }

    // The DynamoDb adapter consumes Koan:Data:Sources:Default:ConnectionString (set by the base class). Like the
    // sibling data fixtures, switch off its per-boot readiness gate: the container already waited on the ready log
    // line, and the gate would probe an HTTPS endpoint whose per-run CA the probe does not trust. S3 tests must read
    // the typed properties, not Settings: S3 has no data adapter.
    protected override IEnumerable<KeyValuePair<string, string?>> ExtraSettings(string connectionString) => new[]
    {
        new KeyValuePair<string, string?>("Koan:Data:DynamoDb:ConnectionString", connectionString),
        new KeyValuePair<string, string?>("Koan:Data:DynamoDb:Readiness:EnableReadinessGating", "false"),
    };
}
