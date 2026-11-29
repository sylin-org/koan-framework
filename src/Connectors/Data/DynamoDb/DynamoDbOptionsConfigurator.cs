using Koan.Core.Adapters;
using Koan.Data.Adapters.Configuration;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.DynamoDb;

/// <summary>
/// Resolves the adapter-level connection string (<c>Koan:Data:DynamoDb:ConnectionString</c>, then
/// <c>ConnectionStrings:DynamoDb</c>, else <c>auto</c>) and normalizes the bounded values. It never probes
/// anything: emulator adoption is a separate, gated, lazily-evaluated decision
/// (<see cref="Runtime.DynamoDbEmulatorAdoption"/>), taken only when a route is still automatic.
/// </summary>
internal sealed class DynamoDbOptionsConfigurator : AdapterOptionsConfigurator<DynamoDbOptions>
{
    protected override string ProviderName => Constants.Configuration.ProviderName;

    public DynamoDbOptionsConfigurator(
        IConfiguration configuration,
        ILogger<DynamoDbOptionsConfigurator> logger,
        IOptions<AdaptersReadinessOptions> readiness)
        : base(configuration, logger, readiness)
    {
    }

    protected override void ConfigureProviderSpecific(DynamoDbOptions options)
    {
        options.ConnectionString = FirstConcrete(
            Configuration[Constants.Configuration.ConnectionString],
            Configuration.GetConnectionString(Constants.Configuration.StandardConnectionStringName))
            ?? Constants.Auto;
        options.TablePrefix = string.IsNullOrWhiteSpace(options.TablePrefix)
            ? Constants.DefaultTablePrefix
            : options.TablePrefix.Trim();
        if (options.MaxScanItems <= 0) options.MaxScanItems = Constants.Limits.MaximumScanItems;
    }

    private static string? FirstConcrete(params string?[] values) =>
        values.FirstOrDefault(static value => !DynamoDbConnection.IsAutomaticValue(value))?.Trim();
}
