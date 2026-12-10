using Koan.Data.Connector.Postgres.Discovery;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Koan.Data.Connector.Postgres.Tests.Specs;

/// <summary>
/// The default postgres account is a development convenience for a local container: never for a remote host,
/// never over an operator's own connection string, and in Production only with consent.
/// </summary>
public sealed class PostgresEmulatorDefaultsSpec
{
    private static NpgsqlConnectionStringBuilder Apply(string candidate, string environment = "Development", params (string Key, string Value)[] settings)
    {
        var values = settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)).ToList();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var adapter = new Exposed(configuration, new Host(environment));
        return new NpgsqlConnectionStringBuilder(adapter.Apply(candidate));
    }

    [Fact(DisplayName = "Postgres discovery: a remote candidate receives no default credential")]
    public void A_remote_candidate_receives_no_default_credential()
    {
        var builder = Apply("postgres://db.example.com:5432/orders");

        builder.Username.Should().BeNullOrEmpty();
        builder.Password.Should().BeNullOrEmpty();
    }

    [Fact(DisplayName = "Postgres discovery: a local candidate receives the default credential")]
    public void A_local_candidate_receives_the_default_credential()
    {
        var builder = Apply("postgres://localhost:5432/orders");

        builder.Username.Should().Be("postgres");
        builder.Password.Should().Be("postgres");
    }

    [Fact(DisplayName = "Postgres discovery: an explicit connection string gains no default credential")]
    public void An_explicit_connection_string_gains_no_default_credential()
    {
        const string Explicit = "Host=127.0.0.1;Port=5432;Database=orders;Username=app";
        var builder = Apply(Explicit, "Development", ("Koan:Data:Postgres:ConnectionString", Explicit));

        builder.Username.Should().Be("app");
        builder.Password.Should().BeNullOrEmpty();
    }

    [Fact(DisplayName = "Postgres discovery: Production refuses the default credential on a local candidate without consent")]
    public void Production_refuses_the_default_credential_without_consent()
    {
        var builder = Apply("postgres://localhost:5432/orders", "Production");

        builder.Username.Should().BeNullOrEmpty();
        builder.Password.Should().BeNullOrEmpty();
    }

    [Fact(DisplayName = "Postgres discovery: Production applies the default credential to a local candidate with the discovery consent key")]
    public void Production_with_consent_applies_the_default_credential()
    {
        var builder = Apply("postgres://localhost:5432/orders", "Production", ("Koan:Discovery:AllowLocalInProduction", "true"));

        builder.Username.Should().Be("postgres");
    }

    private sealed class Exposed(IConfiguration configuration, IHostEnvironment environment)
        : PostgresDiscoveryAdapter(configuration, NullLogger<PostgresDiscoveryAdapter>.Instance, environment)
    {
        public string Apply(string candidate) => ApplyConnectionParameters(candidate, new Dictionary<string, object>());
    }

    private sealed class Host(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "PostgresEmulatorDefaultsSpec";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
