using Koan.Data.Adapters.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Connector.MySql;

internal sealed class MySqlOptionsConfigurator(
    IConfiguration configuration,
    ILogger<MySqlOptionsConfigurator> logger) : AdapterOptionsConfigurator<MySqlOptions>(configuration, logger)
{
    protected override string ProviderName => "MySql";

    protected override void ConfigureProviderSpecific(MySqlOptions options)
    {
        var configured = FirstConcrete(
            Configuration[Infrastructure.Constants.Configuration.ConnectionString],
            Configuration.GetConnectionString("MySql"));
        options.ConnectionString = configured ?? "auto";
        options.Database = ReadProviderConfiguration(
            options.Database, Infrastructure.Constants.Configuration.Database);
    }

    private static string? FirstConcrete(params string?[] values) =>
        values.FirstOrDefault(static value => !IsAutomatic(value));

    private static bool IsAutomatic(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        string.Equals(value.Trim(), "auto", StringComparison.OrdinalIgnoreCase);
}
