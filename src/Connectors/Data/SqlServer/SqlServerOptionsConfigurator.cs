using Koan.Data.Adapters.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Connector.SqlServer;

internal sealed class SqlServerOptionsConfigurator(
    IConfiguration configuration,
    ILogger<SqlServerOptionsConfigurator> logger) : AdapterOptionsConfigurator<SqlServerOptions>(configuration, logger)
{
    protected override string ProviderName => "SqlServer";

    protected override void ConfigureProviderSpecific(SqlServerOptions options)
    {
        var configured = FirstConcrete(
            Configuration[Infrastructure.Constants.Configuration.ConnectionString],
            Configuration.GetConnectionString("SqlServer"));
        options.ConnectionString = configured ?? "auto";
    }

    private static string? FirstConcrete(params string?[] values) =>
        values.FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value));
}
