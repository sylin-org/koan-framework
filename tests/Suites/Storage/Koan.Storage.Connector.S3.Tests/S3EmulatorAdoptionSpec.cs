using Koan.Aws.Shared;
using Koan.Core;
using Koan.Storage.Connector.S3.Discovery;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Koan.Storage.Connector.S3.Tests;

/// <summary>
/// STOR-0013 decision 6: a running local AWS Emulator is adopted only when nothing else was said, and its keys never
/// reach provenance. Each case builds the emulator's own file layout (<c>&lt;root&gt;/&lt;port&gt;/config</c>,
/// <c>emulator_credentials</c>, <c>ca.pem</c>) in a temporary directory, so no real <c>~/.aws</c> is ever read,
/// and passes an explicit environment so the developer's own <c>AWS_*</c> variables cannot decide the outcome.
/// </summary>
public sealed class S3EmulatorAdoptionSpec : IDisposable
{
    private const int Port = 49_297;
    private const string AccessKey = "EMULATOR0123456789AB";
    private const string SecretKey = "0123456789ABCDEF0123456789ABCDEF01234567";
    private const string OperatorValue = "set-by-operator";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "koan-s3-adoption-" + Guid.NewGuid().ToString("N"));

    private static readonly Func<string, string?> NoEnvironment = static _ => null;

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort temp cleanup */ }
    }

    private string WriteEmulator(bool credentials = true)
    {
        var directory = Path.Combine(_root, Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "config"),
            "[default]\n"
            + "region = us-east-1\n"
            + $"endpoint_url = https://0.0.0.0:{Port}\n"
            + $"ca_bundle = /home/emulator/.aws/emulator/{Port}/ca.pem\n"
            + "s3 =\n"
            + "    signature_version = s3v4\n");
        if (credentials)
        {
            File.WriteAllText(Path.Combine(directory, "emulator_credentials"),
                "[default]\n"
                + $"aws_access_key_id = {AccessKey}\n"
                + $"aws_secret_access_key = {SecretKey}\n");
        }

        var ca = Path.Combine(directory, "ca.pem");
        File.WriteAllText(ca, "-----BEGIN CERTIFICATE-----\nTUlJQg==\n-----END CERTIFICATE-----\n");
        return ca;
    }

    [Fact]
    public void A_running_emulator_is_adopted_when_nothing_else_was_configured()
    {
        var ca = WriteEmulator();
        var options = new S3StorageOptions();

        var provenance = S3EmulatorAdoption.TryAdopt(options, gateAllows: true, _root, NoEnvironment);

        provenance.Should().NotBeNull();
        var endpoint = options.Endpoint!.Contains("://", StringComparison.Ordinal)
            ? new Uri(options.Endpoint)
            : new Uri("https://" + options.Endpoint);
        endpoint.Host.Should().Be("127.0.0.1", "a 0.0.0.0 bind address is not a connect address, and S3 path-style needs an IP");
        endpoint.Port.Should().Be(Port);
        endpoint.Scheme.Should().Be(Uri.UriSchemeHttps, "the emulator serves HTTPS only");
        options.UseSsl.Should().BeTrue();
        options.AccessKey.Should().Be(AccessKey);
        options.SecretKey.Should().Be(SecretKey);
        options.Region.Should().Be("us-east-1");
        options.CaCertificatePath.Should().Be(ca, "the host-side sibling ca.pem, never the container path in config");
        options.AutoCreateBuckets.Should().BeTrue("an emulator always starts with no buckets");
        provenance.Should().Contain(Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Provenance_never_carries_a_key()
    {
        WriteEmulator();

        var provenance = S3EmulatorAdoption.TryAdopt(new S3StorageOptions(), gateAllows: true, _root, NoEnvironment);

        provenance.Should().NotBeNull();
        provenance.Should().NotContain(AccessKey).And.NotContain(SecretKey);
        provenance.Should().NotContain(SecretKey[..12]).And.NotContain(AccessKey[8..]);
    }

    [Fact]
    public void An_explicit_endpoint_wins_and_nothing_is_touched()
    {
        WriteEmulator();
        var options = new S3StorageOptions { Endpoint = "https://s3.example.test", AccessKey = "mine", SecretKey = "mine-too" };

        S3EmulatorAdoption.TryAdopt(options, gateAllows: true, _root, NoEnvironment).Should().BeNull();

        options.Endpoint.Should().Be("https://s3.example.test");
        options.AccessKey.Should().Be("mine");
        options.SecretKey.Should().Be("mine-too");
        options.CaCertificatePath.Should().BeNull();
        options.AutoCreateBuckets.Should().BeFalse();
    }

    [Theory]
    [InlineData("AWS_ENDPOINT_URL")]
    [InlineData("AWS_ENDPOINT_URL_S3")]
    [InlineData("AWS_ACCESS_KEY_ID")]
    [InlineData("AWS_SECRET_ACCESS_KEY")]
    [InlineData("AWS_PROFILE")]
    [InlineData("AWS_SESSION_TOKEN")]
    public void An_explicit_AWS_variable_forbids_discovery(string variable)
    {
        WriteEmulator();
        var options = new S3StorageOptions();

        var provenance = S3EmulatorAdoption.TryAdopt(options, gateAllows: true, _root,
            name => string.Equals(name, variable, StringComparison.Ordinal) ? "set-by-operator" : null);

        provenance.Should().BeNull();
        options.Endpoint.Should().BeNull();
        options.AccessKey.Should().BeNull();
    }

    [Fact]
    public void Every_shared_explicit_AWS_variable_is_honoured()
    {
        WriteEmulator();
        foreach (var variable in AwsEmulatorDiscovery.ExplicitAwsEnvironment)
        {
            var options = new S3StorageOptions();
            S3EmulatorAdoption.TryAdopt(options, gateAllows: true, _root,
                name => string.Equals(name, variable, StringComparison.Ordinal) ? "1" : null).Should().BeNull(variable);
            options.Endpoint.Should().BeNull(variable);
        }
    }

    [Fact]
    public void DiscoverEmulator_false_opts_out()
    {
        WriteEmulator();
        var options = new S3StorageOptions { DiscoverEmulator = false };

        S3EmulatorAdoption.TryAdopt(options, gateAllows: true, _root, NoEnvironment).Should().BeNull();
        options.Endpoint.Should().BeNull();
    }

    [Fact]
    public void A_refusing_environment_gate_wins()
    {
        WriteEmulator();
        var options = new S3StorageOptions();

        S3EmulatorAdoption.TryAdopt(options, gateAllows: false, _root, NoEnvironment).Should().BeNull();
        options.Endpoint.Should().BeNull();
    }

    [Fact]
    public void An_emulator_directory_without_credentials_is_not_adopted()
    {
        WriteEmulator(credentials: false);
        var options = new S3StorageOptions();

        S3EmulatorAdoption.TryAdopt(options, gateAllows: true, _root, NoEnvironment).Should().BeNull();
        options.Endpoint.Should().BeNull();
    }

    [Fact]
    public void No_emulator_directory_means_no_adoption()
    {
        var options = new S3StorageOptions();

        S3EmulatorAdoption.TryAdopt(options, gateAllows: true, _root, NoEnvironment).Should().BeNull();
        options.Endpoint.Should().BeNull();
    }

    [Fact]
    public void The_default_option_is_to_discover()
        => new S3StorageOptions().DiscoverEmulator.Should().BeTrue();

    [Theory]
    [InlineData(nameof(S3StorageOptions.AccessKey))]
    [InlineData(nameof(S3StorageOptions.SecretKey))]
    [InlineData(nameof(S3StorageOptions.CaCertificatePath))]
    public void An_explicit_credential_or_trust_root_without_an_endpoint_refuses_adoption(string setting)
    {
        // An operator who configured real keys (leaving the endpoint to the SDK default) must never be silently
        // redirected to an in-memory emulator with their keys replaced by its per-run ones.
        WriteEmulator();
        var options = new S3StorageOptions();
        switch (setting)
        {
            case nameof(S3StorageOptions.AccessKey): options.AccessKey = OperatorValue; break;
            case nameof(S3StorageOptions.SecretKey): options.SecretKey = OperatorValue; break;
            default: options.CaCertificatePath = OperatorValue; break;
        }

        S3EmulatorAdoption.TryAdopt(options, gateAllows: true, _root, NoEnvironment).Should().BeNull();

        options.Endpoint.Should().BeNull();
        options.AccessKey.Should().Be(setting == nameof(S3StorageOptions.AccessKey) ? OperatorValue : null);
        options.SecretKey.Should().Be(setting == nameof(S3StorageOptions.SecretKey) ? OperatorValue : null);
        options.CaCertificatePath.Should().Be(setting == nameof(S3StorageOptions.CaCertificatePath) ? OperatorValue : null);
        options.AutoCreateBuckets.Should().BeFalse();
    }

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Staging", true)]
    [InlineData("Test", true)]
    [InlineData("Production", false)]
    public void The_discovery_magic_is_gated_by_Production(string environment, bool allowed)
        => KoanEnv.Gate.Allows(S3EmulatorDiscoveryConfigurator.Magic, new StubEnvironment(environment)).Should().Be(allowed);

    [Fact]
    public void The_registered_configurator_never_adopts_under_a_Production_host()
    {
        using var services = new ServiceCollection()
            .AddSingleton<IHostEnvironment>(new StubEnvironment(Environments.Production))
            .BuildServiceProvider();
        var configurator = new S3EmulatorDiscoveryConfigurator(services);
        var options = new S3StorageOptions();

        configurator.PostConfigure(null, options);

        options.Endpoint.Should().BeNull();
        options.AccessKey.Should().BeNull();
        options.SecretKey.Should().BeNull();
        options.AutoCreateBuckets.Should().BeFalse();
    }

    private sealed class StubEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Koan.Storage.Connector.S3.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
