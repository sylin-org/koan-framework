using Koan.Data.Adapters.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Vector.Connector.Milvus;

internal sealed class MilvusOptionsConfigurator(
    IConfiguration configuration,
    ILogger<MilvusOptionsConfigurator> logger)
    : AdapterOptionsConfigurator<MilvusOptions>(configuration, logger)
{
    protected override string ProviderName => "Milvus";

    protected override void ConfigureProviderSpecific(MilvusOptions options)
    {
        var explicitEndpoint = Configuration[Infrastructure.Constants.Configuration.Keys.Endpoint];
        var legacyConnection = Configuration[Infrastructure.Constants.Configuration.Keys.LegacyConnectionString]
            ?? Configuration.GetConnectionString("Milvus");

        options.Endpoint = !string.IsNullOrWhiteSpace(explicitEndpoint)
            ? explicitEndpoint
            : !string.IsNullOrWhiteSpace(legacyConnection)
                ? legacyConnection
                : Infrastructure.Constants.Configuration.Automatic;

        options.Database = ReadProviderConfiguration(
            options.Database, Infrastructure.Constants.Configuration.Keys.Database);
        options.Token = EmptyToNull(ReadProviderConfiguration(
            options.Token ?? string.Empty,
            Infrastructure.Constants.Configuration.Keys.Token));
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
