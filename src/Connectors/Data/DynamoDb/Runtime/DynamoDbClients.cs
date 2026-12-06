using System.Collections.Concurrent;
using Amazon;
using Amazon.DynamoDBv2;
using Amazon.Runtime;
using Koan.Aws.Shared;
using Koan.Core.Concurrency;
using Koan.Data.Connector.DynamoDb.Infrastructure;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// Per-route host-owned <see cref="AmazonDynamoDBClient"/> memo over core's <see cref="BoundedMemo{TKey,TValue}"/>
/// (KV3a / core §5.1, §5.4). Two sources on one placement/identity share one low-level client and differ only by table
/// prefix. The adapter supplies only <see cref="AmazonDynamoDBConfig"/>; private-CA trust routes through
/// <see cref="AwsPrivateTrust"/> because the AWS SDK requires an <see cref="Amazon.Runtime.HttpClientFactory"/>
/// subclass rather than <see cref="Koan.Core.Http.AdapterHttp"/>.
/// </summary>
internal sealed class DynamoDbClients(TimeProvider? time = null) : IAsyncDisposable, IDisposable
{
    private readonly BoundedMemo<AwsRoute, ClientEntry> _memo = new(
        Constants.Limits.MaximumClients,
        time: time);
    private readonly ConcurrentDictionary<AwsRoute, BoundedMemo<AwsRoute, ClientEntry>.Lease> _held = new();
    private readonly object _holdGate = new();
    private int _disposed;

    public ValueTask<BoundedMemo<AwsRoute, ClientEntry>.Lease> Rent(AwsRoute connection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        return _memo.Rent(connection, static (route, _) => ValueTask.FromResult(Open(route)), ct);
    }

    public IAmazonDynamoDB Get(DynamoDbRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);
        return Hold(route.Connection).Client;
    }

    private ClientEntry Hold(AwsRoute connection)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        if (_held.TryGetValue(connection, out var held)) return held.Value;

        lock (_holdGate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
            if (_held.TryGetValue(connection, out held)) return held.Value;
            if (_held.Count >= Constants.Limits.MaximumClients)
                throw TooManyClients();
        }

        // Rent outside _holdGate so waiting on a concurrent creation or eviction never blocks under the lock.
        var rent = _memo.Rent(connection, static (route, _) => ValueTask.FromResult(Open(route)));
        var candidate = rent.IsCompletedSuccessfully
            ? rent.Result
            : rent.AsTask().GetAwaiter().GetResult();

        var adopted = false;
        try
        {
            lock (_holdGate)
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
                if (_held.TryGetValue(connection, out held)) return held.Value;
                if (_held.Count >= Constants.Limits.MaximumClients)
                    throw TooManyClients();

                _held[connection] = candidate;
                adopted = true;
                return candidate.Value;
            }
        }
        finally
        {
            if (!adopted)
            {
                var releasing = candidate.DisposeAsync();
                if (!releasing.IsCompletedSuccessfully)
                    releasing.AsTask().GetAwaiter().GetResult();
            }
        }
    }

    private static InvalidOperationException TooManyClients() => new(
        $"DynamoDB reached the host bound of {Constants.Limits.MaximumClients} distinct connections. Reduce routed sources.");

    /// <summary>
    /// Builds one low-level SDK client from <see cref="AwsRoute"/>. When <paramref name="forProbe"/> is true, SDK
    /// retries are disabled so unreachable endpoints answer <c>Unreachable</c> within the probe budget without
    /// altering request wait behavior against a silent socket.
    /// </summary>
    internal static ClientEntry Open(AwsRoute connection, bool forProbe = false)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var config = new AmazonDynamoDBConfig();
        if (forProbe) config.MaxErrorRetry = 0;

        PrivateTrustHttpClientFactory? http = null;
        if (connection.CaCertificatePath is { } caPath)
        {
            http = new PrivateTrustHttpClientFactory(caPath);
            config.HttpClientFactory = http;
        }

        if (connection.Endpoint is { } endpoint)
        {
            config.ServiceURL = endpoint;
            config.AuthenticationRegion = connection.Region ?? AwsEmulatorDiscovery.DefaultRegion;
        }
        else if (connection.Region is { } region)
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(region);
        }

        var client = connection.HasCredentials
            ? new AmazonDynamoDBClient(new BasicAWSCredentials(connection.AccessKey!, connection.SecretKey!), config)
            : new AmazonDynamoDBClient(config);
        return new ClientEntry(client, http);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        BoundedMemo<AwsRoute, ClientEntry>.Lease[] held;
        lock (_holdGate)
        {
            held = [.. _held.Values];
            _held.Clear();
        }

        foreach (var lease in held) await lease.DisposeAsync().ConfigureAwait(false);
        await _memo.DisposeAsync().ConfigureAwait(false);
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    internal sealed class ClientEntry(AmazonDynamoDBClient client, PrivateTrustHttpClientFactory? http) : IDisposable
    {
        public IAmazonDynamoDB Client => client;

        public void Dispose()
        {
            client.Dispose();
            http?.Dispose();
        }
    }

    internal sealed class PrivateTrustHttpClientFactory : HttpClientFactory, IDisposable
    {
        private readonly Lazy<SocketsHttpHandler> _handler;

        public PrivateTrustHttpClientFactory(string caCertificatePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(caCertificatePath);
            _handler = new Lazy<SocketsHttpHandler>(
                () => AwsPrivateTrust.CreateHandler(caCertificatePath),
                LazyThreadSafetyMode.ExecutionAndPublication);
        }

        public override HttpClient CreateHttpClient(IClientConfig clientConfig) =>
            new(_handler.Value, disposeHandler: false);

        public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;

        public override bool DisposeHttpClientsAfterUse(IClientConfig clientConfig) => false;

        public void Dispose()
        {
            if (_handler.IsValueCreated) _handler.Value.Dispose();
        }
    }
}
