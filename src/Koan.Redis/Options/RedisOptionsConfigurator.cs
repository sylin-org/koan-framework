using Koan.Core;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Koan.Redis.Options;

internal sealed class RedisOptionsConfigurator : IConfigureOptions<RedisOptions>
{
    private const string Automatic = "auto";

    private readonly IConfiguration _configuration;
    private readonly ILogger<RedisOptionsConfigurator> _logger;
    private readonly IServiceDiscoveryCoordinator? _discovery;

    public RedisOptionsConfigurator(
        IConfiguration configuration,
        ILogger<RedisOptionsConfigurator> logger,
        IServiceDiscoveryCoordinator? discovery = null)
    {
        _configuration = configuration;
        _logger = logger;
        _discovery = discovery;
    }

    internal RedisOptionsConfigurator(IConfiguration configuration)
        : this(configuration, NullLogger<RedisOptionsConfigurator>.Instance)
    {
    }

    public void Configure(RedisOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.DisableAutoDetection = _configuration.GetValue(
            Infrastructure.Constants.Configuration.DisableAutoDetection,
            options.DisableAutoDetection);

        var configured = ReadExplicitConnection(_configuration);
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

        // `auto` means discover. With discovery off, or nothing answering, the value stays `auto` and the connection
        // provider refuses it with a correction; no address is supplied that nothing answered at.
        options.ConnectionString = options.DisableAutoDetection ? Automatic : Discover();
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

    private string Discover()
    {
        if (_discovery is null)
            return Automatic;

        try
        {
            var context = new DiscoveryContext
            {
                OrchestrationMode = KoanEnv.OrchestrationMode,
                HealthCheckTimeout = TimeSpan.FromMilliseconds(500)
            };
            var result = _discovery
                .DiscoverService(Infrastructure.Constants.Discovery.ServiceName, context)
                .GetAwaiter()
                .GetResult();
            if (result.IsSuccessful && !string.IsNullOrWhiteSpace(result.ServiceUrl))
                return result.ServiceUrl;

            _logger.LogWarning(
                "Redis discovery found no endpoint. {Reason} {Correction}",
                result.ErrorMessage,
                result.Correction);
        }
        catch (Exception error)
        {
            _logger.LogWarning("Redis discovery failed: {Error}", error.GetType().Name);
        }

        return Automatic;
    }

    private static bool IsAuto(string? value)
        => string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), Automatic, StringComparison.OrdinalIgnoreCase);
}
