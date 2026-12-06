using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.Data.Connector.CouchDb.Tests.Specs;

/// <summary>
/// Pins CouchDB credential resolution: when nothing is configured, credentials stay null (zero
/// hardcoded defaults, R20/R31). The official container environment convention
/// (COUCHDB_USER/COUCHDB_PASSWORD) is honored when present, and explicit configuration wins over
/// the environment.
/// </summary>
public sealed class CouchDbDefaultsSpec : IDisposable
{
    private const string UserEnv = "COUCHDB_USER";
    private const string PasswordEnv = "COUCHDB_PASSWORD";

    public CouchDbDefaultsSpec()
    {
        Environment.SetEnvironmentVariable(UserEnv, null);
        Environment.SetEnvironmentVariable(PasswordEnv, null);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(UserEnv, null);
        Environment.SetEnvironmentVariable(PasswordEnv, null);
    }

    private (string Endpoint, string? UserId, string? Password) Resolve(Action<Dictionary<string, string?>>? settings = null)
    {
        var builder = new ConfigurationBuilder();
        if (settings is not null)
        {
            var values = new Dictionary<string, string?>();
            settings(values);
            builder.AddInMemoryCollection(values);
        }
        var options = new CouchDbOptions();
        new CouchDbOptionsConfigurator(
            builder.Build(),
            NullLogger<CouchDbOptionsConfigurator>.Instance).Configure(options);
        return (options.Endpoint, options.UserId, options.Password);
    }

    [Fact]
    public void Nothing_configured_leaves_credentials_and_endpoint_unassumed()
    {
        var (endpoint, userId, password) = Resolve();
        endpoint.Should().Be("auto");
        userId.Should().BeNull();
        password.Should().BeNull();
    }

    [Fact]
    public void Image_environment_convention_is_honored()
    {
        Environment.SetEnvironmentVariable(UserEnv, "couch");
        Environment.SetEnvironmentVariable(PasswordEnv, "other");
        var (_, userId, password) = Resolve();
        userId.Should().Be("couch");
        password.Should().Be("other");
    }

    [Fact]
    public void Explicit_configuration_beats_environment()
    {
        Environment.SetEnvironmentVariable(UserEnv, "couch");
        Environment.SetEnvironmentVariable(PasswordEnv, "other");
        var (_, userId, password) = Resolve(settings =>
        {
            settings["Koan:Data:CouchDb:UserId"] = "configured";
            settings["Koan:Data:CouchDb:Password"] = "configured-pass";
        });
        userId.Should().Be("configured");
        password.Should().Be("configured-pass");
    }
}
