using Koan.Core.Nodes;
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
    private readonly string _configured;
    private readonly AdapterGraph? _graph;
    private readonly RouteHolder<IConnectionMultiplexer> _routes;

    public RedisConnectionProvider(
        IOptions<RedisOptions> options,
        AdapterGraph? graph = null,
        ILogger<RedisConnectionProvider>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _configured = options.Value.ConnectionString?.Trim() ?? "";
        _graph = graph;
        _routes = new RouteHolder<IConnectionMultiplexer>(
            (route, _) => ValueTask.FromResult(RedisConnectionFactory.Connect(route, logger)),
            MaximumEndpoints);
    }

    public string DefaultConnectionString => TryResolveDefault() ?? _configured;

    public IConnectionMultiplexer GetDefault()
        => GetConnection(TryResolveDefault() ?? throw UnresolvedEndpoint());

    public IConnectionMultiplexer GetConnection(string connectionString)
    {
        var resolved = string.IsNullOrWhiteSpace(connectionString) ||
                       string.Equals(connectionString.Trim(), "auto", StringComparison.OrdinalIgnoreCase)
            ? TryResolveDefault() ?? throw UnresolvedEndpoint()
            : connectionString.Trim();
        return _routes.Hold(resolved);
    }

    private string? TryResolveDefault()
    {
        if (!string.IsNullOrWhiteSpace(_configured) &&
            !string.Equals(_configured, "auto", StringComparison.OrdinalIgnoreCase))
        {
            return _configured;
        }

        if (_graph is not null &&
            _graph.TryGetNode(RedisAdapter.NodeId, out var node) &&
            node.Route is { Length: > 0 } route &&
            !string.Equals(route, "auto", StringComparison.OrdinalIgnoreCase))
        {
            return route;
        }

        return null;
    }

    private static InvalidOperationException UnresolvedEndpoint() => new(
        "The Redis backend resolved no endpoint: 'auto' discovered no Redis server answering at its candidates " +
        "(the environment, Aspire, and the well-known local address localhost:6379), or Koan:Redis:DisableAutoDetection " +
        "turned discovery off. Start Redis where discovery looks, or configure ConnectionStrings:Redis.");

    public ValueTask DisposeAsync() => _routes.DisposeAsync();

    public void Dispose() => _routes.Dispose();
}
