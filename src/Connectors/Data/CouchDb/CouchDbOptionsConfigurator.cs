using Koan.Core;
using Koan.Data.Adapters.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Connector.CouchDb;

internal sealed class CouchDbOptionsConfigurator(
    IConfiguration configuration,
    ILogger<CouchDbOptionsConfigurator> logger)
    : AdapterOptionsConfigurator<CouchDbOptions>(configuration, logger)
{
    protected override string ProviderName => Infrastructure.Constants.DisplayName;

    protected override void ConfigureProviderSpecific(CouchDbOptions options)
    {
        var configured = FirstConcrete(
            Configuration[Infrastructure.Constants.Configuration.Endpoint],
            Configuration.GetConnectionString("CouchDb"),
            Configuration[Infrastructure.Constants.Configuration.ConnectionString]);

        options.Endpoint = configured ?? "auto";
        options.Database = ReadProviderConfiguration(
            options.Database, Infrastructure.Constants.Configuration.Database);
        if (string.IsNullOrWhiteSpace(options.Database))
            options.Database = Infrastructure.Constants.DefaultDatabase;

        var configuredUser = Configuration[Infrastructure.Constants.Configuration.UserId];
        var configuredPassword = Configuration[Infrastructure.Constants.Configuration.Password];

        options.UserId = !string.IsNullOrWhiteSpace(configuredUser)
            ? configuredUser
            : FirstNonEmpty(options.UserId, Environment.GetEnvironmentVariable("COUCHDB_USER"));

        options.Password = !string.IsNullOrEmpty(configuredPassword)
            ? configuredPassword
            : FirstNonEmpty(options.Password, Environment.GetEnvironmentVariable("COUCHDB_PASSWORD"));
    }

    private static string? FirstConcrete(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!CouchDbEndpoint.IsAuto(candidate))
                return candidate!.Trim();
        }
        return null;
    }

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
                return candidate;
        }
        return null;
    }
}
