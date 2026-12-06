using Koan.Data.Adapters.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Connector.Firebird;

internal sealed class FirebirdOptionsConfigurator(
    IConfiguration configuration,
    ILogger<FirebirdOptionsConfigurator> logger) : AdapterOptionsConfigurator<FirebirdOptions>(configuration, logger)
{
    protected override string ProviderName => "Firebird";

    protected override void ConfigureProviderSpecific(FirebirdOptions options)
    {
        var configured = FirstConcrete(
            Configuration[Infrastructure.Constants.Configuration.ConnectionString],
            Configuration.GetConnectionString("Firebird"));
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
