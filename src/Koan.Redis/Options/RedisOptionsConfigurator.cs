using Koan.Core.Adapters;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Redis.Options;

internal sealed class RedisOptionsConfigurator(
    IConfiguration configuration,
    ILogger<RedisOptionsConfigurator> logger)
    : AdapterOptionsConfigurator<RedisOptions>(configuration, logger)
{
    private const string Automatic = "auto";

    protected override string ProviderName => "Redis";

    protected override void ConfigureProviderSpecific(RedisOptions options)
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

        // `auto` is resolved at reach by the `"redis"` node, never synchronously during options configuration.
        options.ConnectionString = Automatic;
    }

    internal static string? ReadExplicitConnection(IConfiguration configuration)
    {
        var candidates = new[]
        {
            configuration.GetConnectionString("Redis"),
            configuration[Infrastructure.Constants.Configuration.ConnectionString],
            configuration[Infrastructure.Constants.Discovery.RedisUrl],
            configuration[Infrastructure.Constants.Discovery.RedisConnectionString]
        };

        return candidates.FirstOrDefault(static value => !IsAuto(value));
    }

    internal static bool HasExplicitConnection(IConfiguration configuration)
        => !IsAuto(ReadExplicitConnection(configuration));

    private static bool IsAuto(string? value)
        => string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), Automatic, StringComparison.OrdinalIgnoreCase);
}
