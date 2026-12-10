using Koan.Core.Orchestration;
using Koan.Data.Connector.SqlServer.Discovery;
using Koan.Data.Connector.SqlServer.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.Data.Connector.SqlServer.Tests.Specs;

/// <summary>
/// An operator's connection string reaches the driver as written. Discovery's emulator conveniences
/// (certificate trust, the default sa password) apply only to a candidate it found as a local container.
/// </summary>
public sealed class SqlServerExplicitConfigurationSpec
{
    private const string Explicit =
        "Server=db.example.com,1433;Database=Orders;User ID=app;Password=s3cret;Encrypt=True;TrustServerCertificate=False";

    private static Task<AdapterDiscoveryResult> Discover(string? connectionString)
    {
        var settings = new Dictionary<string, string?>();
        if (connectionString is not null) settings[Constants.Configuration.ConnectionString] = connectionString;
        // A host states its environment; one that names none is Production, where a local candidate is not adopted.
        var host = new DevelopmentHost();
        var adapter = new SqlServerDiscoveryAdapter(
            new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
            NullLogger<SqlServerDiscoveryAdapter>.Instance,
            null,
            host);
        return adapter.Discover(
            new DiscoveryContext { RequireHealthValidation = false, Environment = host },
            TestContext.Current.CancellationToken);
    }

    private sealed class DevelopmentHost : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "SqlServerExplicitConfigurationSpec";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    [Fact(DisplayName = "SQL Server discovery: an explicit connection string keeps its TLS settings and credentials")]
    public async Task An_explicit_connection_string_keeps_its_tls_settings_and_credentials()
    {
        var result = await Discover(Explicit);

        result.DiscoveryMethod.Should().Be("explicit-config");
        var builder = new SqlConnectionStringBuilder(result.ServiceUrl);
        builder.TrustServerCertificate.Should().BeFalse();
        builder.Encrypt.Should().Be(SqlConnectionEncryptOption.Mandatory);
        builder.UserID.Should().Be("app");
        builder.Password.Should().Be("s3cret");
    }

    [Fact(DisplayName = "SQL Server discovery: an explicit connection string without a password gains no default one")]
    public async Task An_explicit_connection_string_without_a_password_gains_no_default_credential()
    {
        var result = await Discover("Server=db.example.com,1433;Database=Orders;Integrated Security=True");

        var builder = new SqlConnectionStringBuilder(result.ServiceUrl);
        builder.UserID.Should().BeEmpty();
        builder.Password.Should().BeEmpty();
    }

    [Fact(DisplayName = "SQL Server discovery: a discovered local candidate still receives the emulator defaults")]
    public async Task A_discovered_local_candidate_receives_the_emulator_defaults()
    {
        var result = await Discover(null);

        result.DiscoveryMethod.Should().NotBe("explicit-config");
        var builder = new SqlConnectionStringBuilder(result.ServiceUrl);
        builder.TrustServerCertificate.Should().BeTrue();
        builder.UserID.Should().Be("sa");
    }
}
