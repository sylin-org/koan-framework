using Koan.Data.Adapters.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Vector.Connector.PgVector;

internal sealed class PgVectorOptionsConfigurator(
    IConfiguration configuration,
    ILogger<PgVectorOptionsConfigurator> logger)
    : AdapterOptionsConfigurator<PgVectorOptions>(configuration, logger)
{
    protected override string ProviderName => "PgVector";

    protected override void ConfigureProviderSpecific(PgVectorOptions options)
    {
        var configured = FirstConcrete(
            Configuration[Infrastructure.Constants.Configuration.Keys.ConnectionString],
            Configuration.GetConnectionString("PgVector"));
        options.ConnectionString = configured ?? Infrastructure.Constants.Configuration.Automatic;
        options.CommandTimeoutSeconds = ReadProviderConfiguration(
            options.CommandTimeoutSeconds,
            Infrastructure.Constants.Configuration.Keys.CommandTimeoutSeconds);
        options.MaxMetadataBytesPerPoint = ReadProviderConfiguration(
            options.MaxMetadataBytesPerPoint,
            Infrastructure.Constants.Configuration.Keys.MaxMetadataBytesPerPoint);
        options.MaxBatchPoints = ReadProviderConfiguration(
            options.MaxBatchPoints,
            Infrastructure.Constants.Configuration.Keys.MaxBatchPoints);
        options.MaxSearchCandidates = ReadProviderConfiguration(
            options.MaxSearchCandidates,
            Infrastructure.Constants.Configuration.Keys.MaxSearchCandidates);
    }

    private static string? FirstConcrete(params string?[] values) =>
        values.FirstOrDefault(static value => !IsAutomatic(value));

    private static bool IsAutomatic(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        string.Equals(value.Trim(), Infrastructure.Constants.Configuration.Automatic, StringComparison.OrdinalIgnoreCase);
}
