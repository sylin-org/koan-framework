using Koan.Data.Adapters.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Vector.Connector.Chroma;

internal sealed class ChromaOptionsConfigurator(
    IConfiguration configuration,
    ILogger<ChromaOptionsConfigurator> logger)
    : AdapterOptionsConfigurator<ChromaOptions>(configuration, logger)
{
    protected override string ProviderName => "Chroma";

    protected override void ConfigureProviderSpecific(ChromaOptions options)
    {
        var explicitEndpoint = Configuration[Infrastructure.Constants.Configuration.Keys.Endpoint];
        var legacyConnection = Configuration[Infrastructure.Constants.Configuration.Keys.LegacyConnectionString]
            ?? Configuration.GetConnectionString("Chroma");

        options.Endpoint = !string.IsNullOrWhiteSpace(explicitEndpoint)
            ? explicitEndpoint
            : !string.IsNullOrWhiteSpace(legacyConnection)
                ? legacyConnection
                : Infrastructure.Constants.Configuration.Automatic;

        options.Tenant = ReadProviderConfiguration(
            options.Tenant, Infrastructure.Constants.Configuration.Keys.Tenant);
        options.Database = ReadProviderConfiguration(
            options.Database, Infrastructure.Constants.Configuration.Keys.Database);
        options.ApiKey = EmptyToNull(ReadProviderConfiguration(
            options.ApiKey ?? string.Empty,
            Infrastructure.Constants.Configuration.Keys.ApiKey));
        options.TimeoutSeconds = ReadProviderConfiguration(
            options.TimeoutSeconds, Infrastructure.Constants.Configuration.Keys.TimeoutSeconds);
        options.MaxMetadataBytesPerPoint = ReadProviderConfiguration(
            options.MaxMetadataBytesPerPoint, Infrastructure.Constants.Configuration.Keys.MaxMetadataBytesPerPoint);
        options.MaxBatchPoints = ReadProviderConfiguration(
            options.MaxBatchPoints, Infrastructure.Constants.Configuration.Keys.MaxBatchPoints);
        options.MaxSearchCandidates = ReadProviderConfiguration(
            options.MaxSearchCandidates, Infrastructure.Constants.Configuration.Keys.MaxSearchCandidates);
        options.MaxResponseBytes = ReadProviderConfiguration(
            options.MaxResponseBytes, Infrastructure.Constants.Configuration.Keys.MaxResponseBytes);
    }

    private static string? EmptyToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
