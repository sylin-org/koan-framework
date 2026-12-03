using Koan.Core.Routes;
using Koan.Redis.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Koan.Redis.Connections;

/// <summary>
/// The host's Redis connections: one multiplexer per distinct connection string, held by the core route holder, which
/// owns how many exist and when each is disposed. This type supplies only how to open one.
/// </summary>
internal sealed class RedisConnectionProvider : IRedisConnectionProvider, IAsyncDisposable, IDisposable
{
    private const int MaximumEndpoints = 128;
    private readonly RouteHolder<IConnectionMultiplexer> _routes;

    public RedisConnectionProvider(IOptions<RedisOptions> options, ILogger<RedisConnectionProvider>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        DefaultConnectionString = options.Value.ConnectionString?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(DefaultConnectionString) ||
            string.Equals(DefaultConnectionString, "auto", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "The Redis backend resolved no endpoint: 'auto' discovered no Redis server answering at its candidates " +
                "(the environment, Aspire, and the well-known local address localhost:6379), or Koan:Redis:DisableAutoDetection " +
                "turned discovery off. Start Redis where discovery looks, or configure ConnectionStrings:Redis.");
        _routes = new RouteHolder<IConnectionMultiplexer>(
            (route, _) => ValueTask.FromResult(RedisConnectionFactory.Connect(route, logger)),
            MaximumEndpoints);
    }

    public string DefaultConnectionString { get; }

    public IConnectionMultiplexer GetDefault() => GetConnection(DefaultConnectionString);

    public IConnectionMultiplexer GetConnection(string connectionString) => _routes.Hold(connectionString);

    public ValueTask DisposeAsync() => _routes.DisposeAsync();

    public void Dispose() => _routes.Dispose();
}
