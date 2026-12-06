using Koan.Core.Concurrency;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Mongo.Options;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Koan.Mongo.Connections;

/// <summary>
/// The host's shared MongoDB clients: one <see cref="MongoClient"/> per distinct connection string held via
/// <see cref="RouteHolder{TClient}"/> (<see cref="BoundedMemo{TKey,TValue}"/> + leases), disposed once with the host.
/// </summary>
internal sealed class MongoClientProvider : IMongoClientProvider, IAsyncDisposable, IDisposable
{
    private const int MaximumRoutes = 128;

    private readonly string _configured;
    private readonly AdapterGraph? _graph;
    private readonly RouteHolder<MongoClient> _routes;

    public MongoClientProvider(
        IOptions<MongoBackendOptions> options,
        AdapterGraph? graph = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _configured = options.Value.ConnectionString?.Trim() ?? string.Empty;
        _graph = graph;
        _routes = new RouteHolder<MongoClient>(
            static (route, _) => ValueTask.FromResult(new MongoClient(route)),
            MaximumRoutes,
            graph?.Time);
    }

    public string DefaultConnectionString => TryResolveDefault() ?? _configured;

    public MongoClient GetDefault() => _routes.Hold(ResolveRoute(null));

    public MongoClient GetClient(string connectionString) => _routes.Hold(ResolveRoute(connectionString));

    public IMongoDatabase GetDatabase(string? connectionString, string databaseName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        return _routes.Hold(ResolveRoute(connectionString)).GetDatabase(databaseName);
    }

    public ValueTask<BoundedMemo<string, MongoClient>.Lease> Rent(
        string? connectionString = null,
        CancellationToken ct = default)
        => _routes.Rent(ResolveRoute(connectionString), ct);

    public async Task Ping(string? connectionString, string databaseName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);
        await using var lease = await Rent(connectionString, ct).ConfigureAwait(false);
        _ = await lease.Value.GetDatabase(databaseName)
            .RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: ct)
            .ConfigureAwait(false);
    }

    private string ResolveRoute(string? connectionString)
    {
        if (!MongoAdapter.IsAuto(connectionString))
            return connectionString!.Trim();

        if (TryResolveDefault() is { } resolved)
            return resolved;

        if (_graph is not null &&
            _graph.TryGetNode(MongoAdapter.NodeId, out var node) &&
            node.Status.State == NodeState.Pending)
        {
            node.Ready().AsTask().GetAwaiter().GetResult();
            if (TryResolveDefault() is { } discovered)
                return discovered;
        }

        throw new InvalidOperationException(
            "The MongoDB backend resolved no endpoint: 'auto' discovered no MongoDB server answering at its " +
            "candidates, or Koan:Mongo:DisableAutoDetection turned discovery off. Configure ConnectionStrings:Mongo.");
    }

    private string? TryResolveDefault()
    {
        if (!MongoAdapter.IsAuto(_configured))
            return _configured;

        if (_graph is not null &&
            _graph.TryGetNode(MongoAdapter.NodeId, out var node) &&
            node.Route is { Length: > 0 } route &&
            !MongoAdapter.IsAuto(route))
        {
            return route;
        }

        return null;
    }

    public ValueTask DisposeAsync() => _routes.DisposeAsync();

    public void Dispose() => _routes.Dispose();
}
