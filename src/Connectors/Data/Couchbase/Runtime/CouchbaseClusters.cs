using System.Net.Sockets;
using System.Text.Json;
using Couchbase;
using Couchbase.Core.Exceptions;
using Couchbase.Core.Exceptions.KeyValue;
using Couchbase.Core.IO.Authentication.Authenticators;
using Couchbase.Core.IO.Serializers;
using Couchbase.Diagnostics;
using Couchbase.KeyValue;
using Koan.Core;
using Koan.Core.Concurrency;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Connector.Couchbase.Infrastructure;
using Koan.Data.Core;
using Koan.Data.Core.Polymorphism;

namespace Koan.Data.Connector.Couchbase.Runtime;

internal static class CouchbaseDocumentSerialization
{
    internal static readonly JsonSerializerOptions Options =
        EntityJsonSerialization.CreateOptions(ComparableScalarEncoding.JsonConverters());
}

internal sealed class CouchbaseClusters(TimeProvider? time = null) : IAsyncDisposable, IDisposable
{
    internal static readonly FailureMap Failures = new FailureMap()
        .For<DocumentExistsException>(AdapterFailureKind.Conflict)
        .For<CasMismatchException>(AdapterFailureKind.Conflict)
        .For<DocumentNotFoundException>(AdapterFailureKind.NotFound)
        .For<AuthenticationFailureException>(AdapterFailureKind.Unauthenticated)
        .For<UnambiguousTimeoutException>(AdapterFailureKind.Timeout)
        .For<AmbiguousTimeoutException>(AdapterFailureKind.Timeout)
        .For<global::Couchbase.Core.Exceptions.TimeoutException>(AdapterFailureKind.Timeout)
        .For<System.TimeoutException>(AdapterFailureKind.Timeout)
        .For<ServiceNotAvailableException>(AdapterFailureKind.Unreachable)
        .For<InvalidArgumentException>(AdapterFailureKind.InvalidRequest)
        .For<ParsingFailureException>(AdapterFailureKind.InvalidRequest)
        .For<HttpRequestException>(AdapterFailureKind.Unreachable)
        .For<SocketException>(AdapterFailureKind.Unreachable)
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), AdapterFailureKind.Unreachable),
            (nameof(AdapterReason.Unauthenticated), AdapterFailureKind.Unauthenticated),
            (nameof(AdapterReason.Misconfigured), AdapterFailureKind.InvalidRequest),
            (nameof(AdapterReason.MissingDependency), AdapterFailureKind.Unreachable));

    private readonly BoundedMemo<ClusterKey, ClusterHandle> _clusters = new(
        capacity: Constants.MaximumRoutes,
        time: time ?? TimeProvider.System);

    private int _clusterCount;
    internal int ClusterCount => Volatile.Read(ref _clusterCount);

    internal async Task<CouchbaseTarget> Target(CouchbaseRoute route, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var key = new ClusterKey(route.ConnectionString, route.Username, route.Password);
        var handle = await _clusters.Get(
            key,
            (k, token) => Connect(k, route.Bucket, route.BootstrapTimeout, route.BootstrapPollInterval, () => Interlocked.Increment(ref _clusterCount), () => Interlocked.Decrement(ref _clusterCount), token),
            ct).ConfigureAwait(false);
        var bucket = await handle.Bucket(route.Bucket, ct).ConfigureAwait(false);
        return new CouchbaseTarget(handle.Cluster, bucket);
    }

    internal static async ValueTask ProbeRoute(
        string connectionString,
        string? username,
        string? password,
        string? bucketName,
        TimeSpan timeout,
        CancellationToken ct)
    {
        if (Uri.TryCreate(connectionString, UriKind.Absolute, out var endpoint) &&
            !string.IsNullOrWhiteSpace(endpoint.Host) &&
            endpoint.Port > 0)
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(endpoint.Host, endpoint.Port, ct).ConfigureAwait(false);
        }

        var sdkTimeout = timeout > TimeSpan.FromMinutes(5) ? timeout : TimeSpan.FromMinutes(5);
        var options = new ClusterOptions
        {
            ConnectionString = connectionString,
            Serializer = SystemTextJsonSerializer.Create(CouchbaseDocumentSerialization.Options),
            KvTimeout = sdkTimeout,
            KvConnectTimeout = sdkTimeout,
            ManagementTimeout = sdkTimeout,
            QueryTimeout = sdkTimeout
        };
        if (!string.IsNullOrWhiteSpace(username))
            options.WithAuthenticator(new PasswordAuthenticator(username, password ?? string.Empty));

        using var cluster = await global::Couchbase.Cluster.ConnectAsync(options).WaitAsync(ct).ConfigureAwait(false);
        await cluster.WaitUntilReadyAsync(
            sdkTimeout,
            new WaitUntilReadyOptions().ServiceTypes(ServiceType.KeyValue)).WaitAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(bucketName))
        {
            var bucket = await cluster.BucketAsync(bucketName).AsTask().WaitAsync(ct).ConfigureAwait(false);
            await bucket.WaitUntilReadyAsync(
                sdkTimeout,
                new WaitUntilReadyOptions().ServiceTypes(ServiceType.KeyValue)).WaitAsync(ct).ConfigureAwait(false);
        }
        _ = await cluster.PingAsync().WaitAsync(ct).ConfigureAwait(false);
    }

    private static async ValueTask<ClusterHandle> Connect(
        ClusterKey key,
        string initialBucket,
        TimeSpan bootstrapTimeout,
        TimeSpan pollInterval,
        Action onCreated,
        Action onDisposed,
        CancellationToken ct)
    {
        var options = new ClusterOptions
        {
            ConnectionString = key.ConnectionString,
            Serializer = SystemTextJsonSerializer.Create(CouchbaseDocumentSerialization.Options)
        };
        if (!string.IsNullOrWhiteSpace(key.Username))
            options.WithAuthenticator(new PasswordAuthenticator(key.Username, key.Password ?? string.Empty));

        var cluster = await global::Couchbase.Cluster.ConnectAsync(options).WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await cluster.WaitUntilReadyAsync(
                bootstrapTimeout,
                new WaitUntilReadyOptions().ServiceTypes(ServiceType.KeyValue, ServiceType.Query))
                .WaitAsync(ct).ConfigureAwait(false);
            var bucket = await cluster.BucketAsync(initialBucket).AsTask().WaitAsync(ct).ConfigureAwait(false);
            await bucket.WaitUntilReadyAsync(
                bootstrapTimeout,
                new WaitUntilReadyOptions().ServiceTypes(ServiceType.KeyValue, ServiceType.Query))
                .WaitAsync(ct).ConfigureAwait(false);
            await WaitForQuery(cluster, bootstrapTimeout, pollInterval, ct).ConfigureAwait(false);
            onCreated();
            return new ClusterHandle(cluster, onDisposed);
        }
        catch
        {
            cluster.Dispose();
            throw;
        }
    }

    private static async Task WaitForQuery(ICluster cluster, TimeSpan timeout, TimeSpan pollInterval, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        Exception? last = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var result = await cluster.QueryAsync<int>(
                    "SELECT RAW 1",
                    new global::Couchbase.Query.QueryOptions().Readonly(true).Timeout(TimeSpan.FromSeconds(5)))
                    .WaitAsync(ct).ConfigureAwait(false);
                await foreach (var value in result.Rows.WithCancellation(ct).ConfigureAwait(false))
                    if (value == 1) return;
            }
            catch (Exception error) when (error is ServiceNotAvailableException or System.TimeoutException or global::Couchbase.Core.Exceptions.TimeoutException)
            {
                last = error;
            }
            await Task.Delay(pollInterval, ct).ConfigureAwait(false);
        }

        throw new System.TimeoutException(
            $"Couchbase Query service did not become ready within {timeout}.",
            last);
    }

    public ValueTask DisposeAsync() => _clusters.DisposeAsync();

    public void Dispose() => _clusters.DisposeAsync().AsTask().GetAwaiter().GetResult();

    private readonly record struct ClusterKey(string ConnectionString, string? Username, string? Password);

    private sealed class ClusterHandle(ICluster cluster, Action onDisposed) : IAsyncDisposable, IDisposable
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, Lazy<Task<IBucket>>> _buckets = new(StringComparer.Ordinal);
        private int _disposed;

        internal ICluster Cluster { get; } = cluster;

        internal Task<IBucket> Bucket(string name, CancellationToken ct)
        {
            Lazy<Task<IBucket>> entry;
            lock (_gate)
            {
                if (!_buckets.TryGetValue(name, out entry!))
                {
                    entry = new Lazy<Task<IBucket>>(
                        () => Cluster.BucketAsync(name).AsTask(),
                        LazyThreadSafetyMode.ExecutionAndPublication);
                    _buckets.Add(name, entry);
                }
            }
            return entry.Value.WaitAsync(ct);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                onDisposed();
                Cluster.Dispose();
            }
        }
    }
}

internal readonly record struct CouchbaseTarget(ICluster Cluster, IBucket Bucket);
