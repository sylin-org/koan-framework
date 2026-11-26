using Koan.Core;
using Koan.Core.Adapters;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Data.Adapters.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Data.Vector.SearchEngine;

/// <summary>Shared options configurator for search-engine vector connectors.</summary>
public abstract class SearchEngineOptionsConfigurator<TOptions> : AdapterOptionsConfigurator<TOptions>
    where TOptions : SearchEngineVectorOptions
{
    private readonly IServiceDiscoveryCoordinator? _discovery;

    protected abstract string Section { get; }
    protected abstract string ProviderId { get; }
    protected abstract string ConnectionStringName { get; }

    protected SearchEngineOptionsConfigurator(
        IConfiguration configuration,
        ILogger logger,
        IOptions<AdaptersReadinessOptions> readiness,
        IServiceDiscoveryCoordinator? discovery = null)
        : base(configuration, logger, readiness) => _discovery = discovery;

    protected override void ConfigureProviderSpecific(TOptions options)
    {
        var section = Section;
        var explicitEndpoint = Configuration[$"{section}:Endpoint"];
        var legacyConnection = Configuration[$"{section}:ConnectionString"]
            ?? Configuration.GetConnectionString(ConnectionStringName);
        options.Endpoint = !string.IsNullOrWhiteSpace(explicitEndpoint)
            ? explicitEndpoint
            : !string.IsNullOrWhiteSpace(legacyConnection) && !IsAutomatic(legacyConnection)
                ? legacyConnection
                : Discover();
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

    private string Discover()
    {
        if (Koan.Core.Configuration.Read(
                Configuration, $"{Section}:DisableAutoDetection", false) || _discovery is null)
            return SearchEngineConstants.Defaults.Endpoint;
        try
        {
            var result = _discovery.DiscoverService(ProviderId, new DiscoveryContext
            {
                OrchestrationMode = KoanEnv.OrchestrationMode,
                HealthCheckTimeout = TimeSpan.FromMilliseconds(500)
            }).GetAwaiter().GetResult();
            return result.IsSuccessful && !string.IsNullOrWhiteSpace(result.ServiceUrl)
                ? result.ServiceUrl
                : SearchEngineConstants.Defaults.Endpoint;
        }
        catch (Exception error)
        {
            LogDiscovery(LogLevel.Warning, "fallback", ("reason", error.GetType().Name));
            return SearchEngineConstants.Defaults.Endpoint;
        }
    }

    private static bool IsAutomatic(string value) =>
        string.Equals(value.Trim(), SearchEngineConstants.Automatic, StringComparison.OrdinalIgnoreCase);

    private static string? EmptyToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
