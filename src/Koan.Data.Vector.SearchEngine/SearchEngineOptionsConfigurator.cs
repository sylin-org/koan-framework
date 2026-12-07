using Koan.Data.Adapters.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Vector.SearchEngine;

/// <summary>Shared options configurator for search-engine vector connectors.</summary>
public abstract class SearchEngineOptionsConfigurator<TOptions> : AdapterOptionsConfigurator<TOptions>
    where TOptions : SearchEngineVectorOptions
{
    protected abstract string Section { get; }
    protected abstract string ProviderId { get; }
    protected abstract string ConnectionStringName { get; }

    protected SearchEngineOptionsConfigurator(
        IConfiguration configuration,
        ILogger logger)
        : base(configuration, logger)
    {
    }

    protected override void ConfigureProviderSpecific(TOptions options)
    {
        var section = Section;
        var explicitEndpoint = Configuration[$"{section}:Endpoint"];
        var legacyConnection = Configuration[$"{section}:ConnectionString"]
            ?? Configuration.GetConnectionString(ConnectionStringName);

        options.Endpoint = !string.IsNullOrWhiteSpace(explicitEndpoint)
            ? explicitEndpoint
            : !string.IsNullOrWhiteSpace(legacyConnection)
                ? legacyConnection
                : SearchEngineConstants.Automatic;

        options.ApiKey = EmptyToNull(ReadProviderConfiguration(
            options.ApiKey ?? string.Empty, $"{section}:ApiKey"));
        options.Username = EmptyToNull(ReadProviderConfiguration(
            options.Username ?? string.Empty, $"{section}:Username"));
        options.Password = EmptyToNull(ReadProviderConfiguration(
            options.Password ?? string.Empty, $"{section}:Password"));
        options.TimeoutSeconds = ReadProviderConfiguration(
            options.TimeoutSeconds, $"{section}:TimeoutSeconds");
        options.MaxMetadataBytesPerPoint = ReadProviderConfiguration(
            options.MaxMetadataBytesPerPoint, $"{section}:MaxMetadataBytesPerPoint");
        options.MaxBatchPoints = ReadProviderConfiguration(
            options.MaxBatchPoints, $"{section}:MaxBatchPoints");
        options.MaxRequestBytes = ReadProviderConfiguration(
            options.MaxRequestBytes, $"{section}:MaxRequestBytes");
        options.MaxSearchCandidates = ReadProviderConfiguration(
            options.MaxSearchCandidates, $"{section}:MaxSearchCandidates");
        options.MaxResponseBytes = ReadProviderConfiguration(
            options.MaxResponseBytes, $"{section}:MaxResponseBytes");
    }

    private static string? EmptyToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
