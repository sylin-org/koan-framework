using Koan.Data.Adapters.Configuration;
using Koan.Data.Relational.Orchestration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Connector.Cockroach;

internal sealed class CockroachOptionsConfigurator(
    IConfiguration configuration,
    ILogger<CockroachOptionsConfigurator> logger)
    : AdapterOptionsConfigurator<CockroachOptions>(configuration, logger)
{
    protected override string ProviderName => "Cockroach";

    protected override void ConfigureProviderSpecific(CockroachOptions options)
    {
        options.ConnectionString =
            FirstConcrete(
                Configuration[Infrastructure.Constants.Configuration.ConnectionString],
                Configuration.GetConnectionString("Cockroach"))
            ?? "auto";

        // The section is bound onto the options (DdlPolicy, SchemaMatching, AllowProductionDdl, NamingStyle,
        // Separator); the documented SchemaMatchingMode spelling is honoured too, and wins when both are set.
        if (Enum.TryParse<RelationalSchemaMatchingMode>(
                Configuration[Infrastructure.Constants.Configuration.SchemaMatchingMode], ignoreCase: true, out var matching))
            options.SchemaMatching = matching;
    }

    private static string? FirstConcrete(params string?[] values) =>
        values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value));
}
