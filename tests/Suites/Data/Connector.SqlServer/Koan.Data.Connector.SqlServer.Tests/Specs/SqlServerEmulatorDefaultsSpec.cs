using Koan.Data.Connector.SqlServer.Discovery;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.Data.Connector.SqlServer.Tests.Specs;

/// <summary>
/// The sa account, its published password, and an accepted self-signed certificate are a development
/// convenience for a local container: never for a remote host, never over a declared TLS setting, and in
/// Production only with consent.
/// </summary>
public sealed class SqlServerEmulatorDefaultsSpec
{
    private static SqlConnectionStringBuilder Apply(string candidate, string environment = "Development", params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)))
            .Build();
        var adapter = new Exposed(configuration, new Host(environment));
        return new SqlConnectionStringBuilder(adapter.Apply(candidate));
    }

    [Fact(DisplayName = "SQL Server discovery: a remote candidate receives no emulator credential or certificate trust")]
    public void A_remote_candidate_receives_no_emulator_defaults()
    {
        var builder = Apply("mssql://db.example.com:1433/Orders");

        builder.UserID.Should().BeEmpty();
        builder.Password.Should().BeEmpty();
        builder.TrustServerCertificate.Should().BeFalse();
    }

    [Fact(DisplayName = "SQL Server discovery: a local candidate keeps the TLS settings it declares")]
    public void A_local_candidate_keeps_its_declared_tls_settings()
    {
        var builder = Apply("Server=127.0.0.1,1433;Database=Orders;Encrypt=True;TrustServerCertificate=False");

        builder.TrustServerCertificate.Should().BeFalse();
        builder.Encrypt.Should().Be(SqlConnectionEncryptOption.Mandatory);
        builder.UserID.Should().Be("sa");
    }

    [Fact(DisplayName = "SQL Server discovery: Production refuses the emulator defaults on a local candidate without consent")]
    public void Production_refuses_the_emulator_defaults_without_consent()
    {
        var builder = Apply("mssql://localhost:1433/Orders", "Production");

        builder.UserID.Should().BeEmpty();
        builder.Password.Should().BeEmpty();
        builder.TrustServerCertificate.Should().BeFalse();
    }

    [Fact(DisplayName = "SQL Server discovery: Production applies the emulator defaults to a local candidate with the discovery consent key")]
    public void Production_with_consent_applies_the_emulator_defaults()
    {
        var builder = Apply("mssql://localhost:1433/Orders", "Production", ("Koan:Discovery:AllowLocalInProduction", "true"));

        builder.UserID.Should().Be("sa");
        builder.TrustServerCertificate.Should().BeTrue();
    }

    private sealed class Exposed(IConfiguration configuration, IHostEnvironment environment)
        : SqlServerDiscoveryAdapter(configuration, NullLogger<SqlServerDiscoveryAdapter>.Instance, null, environment)
    {
        public string Apply(string candidate) => ApplyConnectionParameters(candidate, new Dictionary<string, object>());
    }

    private sealed class Host(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "SqlServerEmulatorDefaultsSpec";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
