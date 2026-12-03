using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Redis.Initialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using Koan.Core.Routes;
using Koan.Core.Failures;

namespace Koan.Redis.Discovery;

/// <summary>Discovers and validates the shared Redis backend independently of any consuming pillar.</summary>
public sealed class RedisDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<RedisDiscoveryAdapter> logger)
    : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Infrastructure.Constants.Discovery.ServiceName;
    public override string[] Aliases => ["cache"];

    protected override Type GetFactoryType() => typeof(RedisModule);

    public override async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        Task<ConnectionMultiplexer>? connecting = null;
        try
        {
            var options = ConfigurationOptions.Parse(route);
            options.AbortOnConnectFail = true;
            connecting = ConnectionMultiplexer.ConnectAsync(options);
            using var connection = await connecting.WaitAsync(ct).ConfigureAwait(false);
            await connection.GetDatabase().PingAsync().WaitAsync(ct).ConfigureAwait(false);
            return ProbeResult.Reached("Redis answered a ping.");
        }
        catch (RedisConnectionException error) when (error.FailureType == ConnectionFailureType.AuthenticationFailure)
        {
            return ProbeResult.Failed(AdapterReason.Unauthenticated, "Redis answered and refused the credential.",
                "Configure the Redis password in the connection string (password=...).");
        }
        catch (Exception error)
        {
            // A connection abandoned at the deadline still completes; dispose it then.
            if (connecting is { IsCompleted: false })
                _ = connecting.ContinueWith(static opened => opened.Result.Dispose(),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            return Unanswered(error);
        }
    }

    protected override string? ReadExplicitConfiguration()
        => Options.RedisOptionsConfigurator.ReadExplicitConnection(_configuration);

    protected override IEnumerable<DiscoveryCandidate> GetEnvironmentCandidates()
    {
        var values = Environment.GetEnvironmentVariable("REDIS_URLS") ??
                     Environment.GetEnvironmentVariable("REDIS_CONNECTION_STRINGS");
        return string.IsNullOrWhiteSpace(values)
            ? []
            : values.Split([';', ','], StringSplitOptions.RemoveEmptyEntries)
                .Select(static value => new DiscoveryCandidate(
                    value.Trim(),
                    "environment-redis-urls",
                    DiscoveryCandidatePriority.Environment));
    }

    protected override string ApplyConnectionParameters(string baseUrl, IDictionary<string, object> parameters)
    {
        var options = ConfigurationOptions.Parse(baseUrl);
        if (parameters.TryGetValue("password", out var password))
            options.Password = Convert.ToString(password);
        if (parameters.TryGetValue("database", out var database) && int.TryParse(Convert.ToString(database), out var db))
            options.DefaultDatabase = db;
        return options.ToString(includePassword: true);
    }

    protected override string? ReadAspireServiceDiscovery()
        => _configuration["services:redis:default:0"];
}
