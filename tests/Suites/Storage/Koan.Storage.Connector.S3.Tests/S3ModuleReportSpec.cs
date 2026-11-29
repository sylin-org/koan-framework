using System.Globalization;
using Koan.Storage.Connector.S3.Discovery;
using Koan.Storage.Connector.S3.Infrastructure;
using Koan.Storage.Connector.S3.Initialization;
using Microsoft.Extensions.Configuration;

namespace Koan.Storage.Connector.S3.Tests;

/// <summary>
/// STOR-0013 decision 6, "the facts cannot disagree": the emulator decision <see cref="S3StorageModule"/> reports is
/// the one <see cref="S3EmulatorAdoption"/> makes for options bound from the same configuration. In particular keys or
/// a trust root configured without an endpoint refuse adoption, so the facts must not claim
/// <c>(aws-emulator auto)</c> for them, and the configured values never appear in what is reported.
/// The emulator layout is written to a temporary root and the environment is explicit, as in S3EmulatorAdoptionSpec.
/// </summary>
public sealed class S3ModuleReportSpec : IDisposable
{
    private const int Port = 49_298;
    private const string OperatorValue = "operator-configured-0123456789";
    private const string NoSetting = "";

    private static readonly Func<string, string?> NoEnvironment = static _ => null;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "koan-s3-report-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort temp cleanup */ }
    }

    private void WriteEmulator()
    {
        var directory = Path.Combine(_root, Port.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "config"),
            "[default]\n"
            + "region = us-east-1\n"
            + $"endpoint_url = https://0.0.0.0:{Port}\n");
        File.WriteAllText(Path.Combine(directory, "emulator_credentials"),
            "[default]\n"
            + "aws_access_key_id = EMULATOR0123456789AB\n"
            + "aws_secret_access_key = 0123456789ABCDEF0123456789ABCDEF01234567\n");
        File.WriteAllText(Path.Combine(directory, "ca.pem"), "-----BEGIN CERTIFICATE-----\nTUlJQg==\n-----END CERTIFICATE-----\n");
    }

    private static IConfiguration Configuration(string setting)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (setting != NoSetting) values[$"{S3StorageConstants.Configuration.Section}:{setting}"] = OperatorValue;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    [Theory]
    [InlineData(NoSetting, true)]
    [InlineData(S3StorageConstants.Configuration.Keys.AccessKey, false)]
    [InlineData(S3StorageConstants.Configuration.Keys.SecretKey, false)]
    [InlineData(S3StorageConstants.Configuration.Keys.CaCertificatePath, false)]
    public void The_reported_emulator_decision_is_the_decision_the_bound_options_get(string setting, bool adopts)
    {
        WriteEmulator();
        var cfg = Configuration(setting);

        // The real decision: options bound from this configuration, through the adoption the post-configure runs.
        var bound = new S3StorageOptions();
        cfg.GetSection(S3StorageConstants.Configuration.Section).Bind(bound);
        var adopted = S3EmulatorAdoption.TryAdopt(bound, gateAllows: true, _root, NoEnvironment);

        var reported = S3StorageModule.ReportedEmulator(cfg, gateAllows: true, _root, NoEnvironment);

        (adopted is not null).Should().Be(adopts);
        (reported is not null).Should().Be(adopts, "the facts report exactly what the provider's options decided");
        reported.Should().Be(adopted);
        if (reported is not null) reported.Should().NotContain(OperatorValue);
    }

    [Fact]
    public void A_refusing_gate_is_reported_as_no_adoption()
    {
        WriteEmulator();

        S3StorageModule.ReportedEmulator(Configuration(NoSetting), gateAllows: false, _root, NoEnvironment).Should().BeNull();
    }
}
