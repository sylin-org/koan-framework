using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.Data.Connector.CouchDb.Tests.Specs;

/// <summary>
/// Pins CouchDB credential resolution: when nothing is configured, credentials stay null (zero
/// hardcoded defaults, R20/R31). The official container convention (COUCHDB_USER/COUCHDB_PASSWORD)
/// is honored when the host's configuration carries it (the standard hosts' environment provider
/// supplies those keys), and explicit Koan configuration wins over the convention.
/// </summary>
public sealed class CouchDbDefaultsSpec
{
    private const string UserKey = "COUCHDB_USER";
    private const string PasswordKey = "COUCHDB_PASSWORD";

    private static (string Endpoint, string? UserId, string? Password) Resolve(Action<Dictionary<string, string?>>? settings = null)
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
        var (_, userId, password) = Resolve(settings =>
        {
            settings[UserKey] = "couch";
            settings[PasswordKey] = "other";
        });
        userId.Should().Be("couch");
        password.Should().Be("other");
    }

    [Fact]
    public void Explicit_configuration_beats_environment()
    {
        var (_, userId, password) = Resolve(settings =>
        {
            settings[UserKey] = "couch";
            settings[PasswordKey] = "other";
            settings["Koan:Data:CouchDb:UserId"] = "configured";
            settings["Koan:Data:CouchDb:Password"] = "configured-pass";
        });
        userId.Should().Be("configured");
        password.Should().Be("configured-pass");
    }

    [Fact]
    public void The_convention_one_configuration_carries_is_not_seen_by_another()
    {
        var (_, userA, passwordA) = Resolve(settings =>
        {
            settings[UserKey] = "host-a";
            settings[PasswordKey] = "secret-a";
        });
        var (_, userB, passwordB) = Resolve();

        userA.Should().Be("host-a");
        passwordA.Should().Be("secret-a");
        userB.Should().BeNull("the convention was configured for the other host only");
        passwordB.Should().BeNull();
    }
}
