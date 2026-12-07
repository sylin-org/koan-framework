using Koan.Data.Adapters.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Vector.Connector.Weaviate;

internal sealed class WeaviateOptionsConfigurator(
    IConfiguration configuration,
    ILogger<WeaviateOptionsConfigurator> logger)
    : AdapterOptionsConfigurator<WeaviateOptions>(configuration, logger)
{
    protected override string ProviderName => "Weaviate";

    protected override void ConfigureProviderSpecific(WeaviateOptions options)
    {
        var explicitEndpoint = Configuration[Infrastructure.Constants.Configuration.Keys.Endpoint];
        var legacyConnection = Configuration[Infrastructure.Constants.Configuration.Keys.LegacyConnectionString]
            ?? Configuration.GetConnectionString("Weaviate");

        options.Endpoint = !string.IsNullOrWhiteSpace(explicitEndpoint)
            ? explicitEndpoint
            : !string.IsNullOrWhiteSpace(legacyConnection)
                ? legacyConnection
                : Infrastructure.Constants.Configuration.Automatic;

        options.ApiKey = EmptyToNull(ReadProviderConfiguration(
            options.ApiKey ?? string.Empty, Infrastructure.Constants.Configuration.Keys.ApiKey));
        options.TimeoutSeconds = ReadProviderConfiguration(
            options.TimeoutSeconds, Infrastructure.Constants.Configuration.Keys.TimeoutSeconds);
        options.VisibilityTimeoutSeconds = ReadProviderConfiguration(
            options.VisibilityTimeoutSeconds, Infrastructure.Constants.Configuration.Keys.VisibilityTimeoutSeconds);
        options.MaxMetadataBytesPerPoint = ReadProviderConfiguration(
            options.MaxMetadataBytesPerPoint, Infrastructure.Constants.Configuration.Keys.MaxMetadataBytesPerPoint);
        options.MaxBatchPoints = ReadProviderConfiguration(
            options.MaxBatchPoints, Infrastructure.Constants.Configuration.Keys.MaxBatchPoints);
        options.MaxClearPoints = ReadProviderConfiguration(
            options.MaxClearPoints, Infrastructure.Constants.Configuration.Keys.MaxClearPoints);
        options.MaxSearchCandidates = ReadProviderConfiguration(
            options.MaxSearchCandidates, Infrastructure.Constants.Configuration.Keys.MaxSearchCandidates);
        options.MaxResponseBytes = ReadProviderConfiguration(
            options.MaxResponseBytes, Infrastructure.Constants.Configuration.Keys.MaxResponseBytes);
    }

    private static string? EmptyToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
