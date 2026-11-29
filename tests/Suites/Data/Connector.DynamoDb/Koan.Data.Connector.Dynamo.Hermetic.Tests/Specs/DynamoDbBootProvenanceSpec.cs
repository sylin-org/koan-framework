using Koan.Core.Provenance;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Koan.Data.Connector.DynamoDb.Initialization;
using Koan.Data.Connector.DynamoDb.Runtime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs;

/// <summary>
/// Boot description is observation only: it never contacts an endpoint, and the AWS Emulator adoption it
/// reports carries the endpoint and port, never the emulator's per-run keys.
/// </summary>
public sealed class DynamoDbBootProvenanceSpec : IDisposable
{
    private const string ModuleName = "Koan.Data.Connector.DynamoDb";
    private const int Port = 49298;
    private const string AccessKey = "EMULATORFEDCBA987654";
    private const string SecretKey = "FEDCBA9876543210FEDCBA9876543210FEDCBA98";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "koan-dynamodb-provenance-" + Guid.NewGuid().ToString("N"));

    public DynamoDbBootProvenanceSpec()
    {
        var directory = Path.Combine(_root, Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "config"), "[default]\nregion = us-east-1\nendpoint_url = https://0.0.0.0:49298\n");
        File.WriteAllText(Path.Combine(directory, "emulator_credentials"),
            $"[default]\naws_access_key_id = {AccessKey}\naws_secret_access_key = {SecretKey}\n");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Module_reporting_never_parses_or_dials_the_configured_connection()
    {
        // A connection string no client could be built from: route resolution rejects it, so a report that
        // parsed it, built a client, or dialed it would throw here. Reporting only notes that one is configured.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Data:DynamoDb:ConnectionString"] = "Endpoint=not-an-absolute-url;AccessKey=A"
            })
            .Build();
        var registry = ProvenanceRegistry.Instance;
        var module = registry.GetOrCreateModule("data", ModuleName);

        var report = () => new DynamoDbModule().Report(module, configuration, new TestHostEnvironment(Environments.Development));

        report.Should().NotThrow();
        var reported = registry.CurrentSnapshot.FindModule("data", ModuleName);
        reported.Should().NotBeNull();
        reported!.Settings.Should().Contain(setting =>
            setting.Key == Constants.Provenance.EmulatorAdoption &&
            setting.Value == Constants.EmulatorOutcomes.Configured);
    }

    [Fact]
    public void An_adopted_emulator_is_reported_redacted()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Data:DynamoDb:EmulatorDirectory"] = _root
            })
            .Build();
        var registry = ProvenanceRegistry.Instance;
        var module = registry.GetOrCreateModule("data", ModuleName);

        new DynamoDbModule().Report(module, configuration, new TestHostEnvironment(Environments.Development));

        // The module reads the real process environment, so which outcome it reports depends on the machine;
        // whatever it reports must never carry a key.
        var setting = registry.CurrentSnapshot.FindModule("data", ModuleName)!.Settings
            .Single(candidate => candidate.Key == Constants.Provenance.EmulatorAdoption);
        setting.Value.Should().NotContain(AccessKey).And.NotContain(SecretKey);

        // The adopted path itself, deterministically: the same observation with no AWS_* variable set.
        var adopted = DynamoDbEmulatorAdoption.Observe(
            configuration, new TestHostEnvironment(Environments.Development), _ => null);
        adopted.Outcome.Should().Be(Constants.EmulatorOutcomes.Adopted);
        foreach (var text in new[] { adopted.Describe(), adopted.ToString() })
        {
            text.Should().Contain($"127.0.0.1:{Port}");
            text.Should().NotContain(AccessKey).And.NotContain(SecretKey);
        }
    }

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Koan.Data.Connector.DynamoDb.Tests";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
