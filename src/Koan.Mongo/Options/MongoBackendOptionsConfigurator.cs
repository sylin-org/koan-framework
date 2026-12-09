using Koan.Core.Adapters;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Mongo.Options;

internal sealed class MongoBackendOptionsConfigurator(
    IConfiguration configuration,
    ILogger<MongoBackendOptionsConfigurator> logger)
    : AdapterOptionsConfigurator<MongoBackendOptions>(configuration, logger)
{
    protected override string ProviderName => "Mongo";

    protected override void ConfigureProviderSpecific(MongoBackendOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.DisableAutoDetection = Configuration.GetValue(
            Infrastructure.Constants.Configuration.DisableAutoDetection,
            options.DisableAutoDetection);

        var configured = ReadExplicitConnection(Configuration);
        if (!IsAuto(configured))
        {
            options.ConnectionString = configured!.Trim();
            return;
        }

        if (!IsAuto(options.ConnectionString))
        {
            options.ConnectionString = options.ConnectionString.Trim();
            return;
        }

        // `auto` is resolved at reach by the `"mongo"` node, never synchronously during options configuration.
        options.ConnectionString = Infrastructure.Constants.Configuration.Auto;
    }

    internal static string? ReadExplicitConnection(IConfiguration configuration)
    {
        var owner = configuration["Koan:Data:Sources:Default:Adapter"];
        var mongoOwnsDefault = string.IsNullOrWhiteSpace(owner) ||
                               string.Equals(owner, "mongo", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(owner, "mongodb", StringComparison.OrdinalIgnoreCase);

        string?[] candidates = mongoOwnsDefault
            ? [
                configuration.GetConnectionString("Mongo"),
                configuration[Infrastructure.Constants.Configuration.ConnectionString],
                configuration["Koan:Data:Sources:Default:ConnectionString"],
                configuration[Infrastructure.Constants.Configuration.DefaultSourceConnectionString],
                configuration[Infrastructure.Constants.Configuration.DataConnectionString]
            ]
            : [
                configuration.GetConnectionString("Mongo"),
                configuration[Infrastructure.Constants.Configuration.ConnectionString],
                configuration[Infrastructure.Constants.Configuration.DefaultSourceConnectionString],
                configuration[Infrastructure.Constants.Configuration.DataConnectionString]
            ];

        return candidates.FirstOrDefault(static value => !IsAuto(value));
    }

    private static bool IsAuto(string? value)
        => string.IsNullOrWhiteSpace(value) ||
           string.Equals(value.Trim(), Infrastructure.Constants.Configuration.Auto, StringComparison.OrdinalIgnoreCase);
}
