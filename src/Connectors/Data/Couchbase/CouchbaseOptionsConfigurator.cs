using Koan.Data.Adapters.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Connector.Couchbase;

internal sealed class CouchbaseOptionsConfigurator(
    IConfiguration configuration,
    ILogger<CouchbaseOptionsConfigurator> logger)
    : AdapterOptionsConfigurator<CouchbaseOptions>(configuration, logger)
{
    protected override string ProviderName => Infrastructure.Constants.DisplayName;

    protected override void ConfigureProviderSpecific(CouchbaseOptions options)
    {
        var configured = FirstConcrete(
            Configuration[Infrastructure.Constants.Configuration.ConnectionString],
            Configuration.GetConnectionString("Couchbase"));
        options.ConnectionString = configured ?? "auto";
        options.Bucket = ReadProviderConfiguration(
            options.Bucket, Infrastructure.Constants.Configuration.Bucket);

        var configuredUser = Configuration[Infrastructure.Constants.Configuration.Username];
        var configuredPass = Configuration[Infrastructure.Constants.Configuration.Password];

        options.Username = !string.IsNullOrWhiteSpace(configuredUser)
            ? configuredUser
            : FirstNonEmpty(options.Username, Environment.GetEnvironmentVariable("COUCHBASE_USERNAME"));

        options.Password = !string.IsNullOrEmpty(configuredPass)
            ? configuredPass
            : FirstNonEmpty(options.Password, Environment.GetEnvironmentVariable("COUCHBASE_PASSWORD"));
    }

    private static string? FirstConcrete(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value) &&
                !string.Equals(value.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
            {
                return value.Trim();
            }
        }
        return null;
    }

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value));
}
