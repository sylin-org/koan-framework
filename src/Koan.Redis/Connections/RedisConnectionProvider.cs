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
            MaximumEndpoints,
            graph?.Time);
    }

    public string DefaultConnectionString => TryResolveDefault() ?? _configured;

    public IConnectionMultiplexer GetDefault()
        => _routes.Hold(ResolveDefault());

    public IConnectionMultiplexer GetConnection(string connectionString)
    {
        var resolved = string.IsNullOrWhiteSpace(connectionString) ||
                       string.Equals(connectionString.Trim(), "auto", StringComparison.OrdinalIgnoreCase)
            ? ResolveDefault()
            : connectionString.Trim();
        return _routes.Hold(resolved);
    }

    private string ResolveDefault()
    {
        if (TryResolveDefault() is { } resolved) return resolved;

        // Wait for an unstarted or in-flight shared "redis" node run rather than racing AdapterGraphStartup.
        if (_graph is not null &&
            _graph.TryGetNode(RedisAdapter.NodeId, out var node) &&
            node.Status.State == NodeState.Pending)
        {
            node.Ready().AsTask().GetAwaiter().GetResult();
            if (TryResolveDefault() is { } discovered) return discovered;
        }

        throw UnresolvedEndpoint();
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
