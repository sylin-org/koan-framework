using Koan.Data.Adapters.Configuration;
using Koan.Data.Relational.Orchestration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Connector.Postgres;

internal sealed class PostgresOptionsConfigurator(
    IConfiguration configuration,
    ILogger<PostgresOptionsConfigurator> logger)
    : AdapterOptionsConfigurator<PostgresOptions>(configuration, logger)
{
    protected override string ProviderName => "Postgres";

    protected override void ConfigureProviderSpecific(PostgresOptions options)
    {
        options.ConnectionString =
            FirstConcrete(
                Configuration[Infrastructure.Constants.Configuration.ConnectionString],
                Configuration.GetConnectionString("Postgres"))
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
