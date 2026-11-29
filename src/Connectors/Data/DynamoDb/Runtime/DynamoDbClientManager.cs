using Amazon;
using Amazon.DynamoDBv2;
using Amazon.Runtime;
using Koan.Aws.Shared;
using Koan.Data.Connector.DynamoDb.Infrastructure;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// One low-level <see cref="AmazonDynamoDBClient"/> per distinct connection, host-owned and bounded. Two
/// sources on one endpoint with one identity share a client and differ only by table prefix; a disposed host
/// releases every client and the HTTP stack it owns. No object-persistence or document model is used — the
/// low-level client is the only SDK surface, which keeps the adapter free of SDK reflection (NativeAOT).
/// </summary>
internal sealed class DynamoDbClientManager : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<DynamoDbConnection, Entry> _clients = new();

    public IAmazonDynamoDB Get(DynamoDbRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);
        lock (_gate)
        {
            if (_clients.TryGetValue(route.Connection, out var existing)) return existing.Client;
            if (_clients.Count >= Constants.Limits.MaximumClients)
                throw new InvalidOperationException(
                    $"DynamoDB reached the host bound of {Constants.Limits.MaximumClients} distinct connections. Reduce routed sources.");
            var created = Create(route.Connection);
            _clients[route.Connection] = created;
            return created.Client;
        }
    }

    /// <summary>
    /// Builds the SDK client. A custom endpoint sets <c>ServiceURL</c> plus the SigV4 signing region
    /// (<c>AuthenticationRegion</c>, <c>us-east-1</c> when unset, the AWS Emulator's region); without one the
    /// configured region (or the SDK's own region resolution) selects the regional AWS endpoint. Explicit keys
    /// become <see cref="BasicAWSCredentials"/>; without them the SDK's default credential chain applies.
    /// </summary>
    internal static Entry Create(DynamoDbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var config = new AmazonDynamoDBConfig();
        DynamoDbHttpClientFactory? http = null;
        if (connection.CaCertificatePath is { } caPath)
        {
            http = new DynamoDbHttpClientFactory(caPath);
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
        return new Entry(client, http);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var entry in _clients.Values) entry.Dispose();
            _clients.Clear();
        }
    }

    internal sealed class Entry(AmazonDynamoDBClient client, DynamoDbHttpClientFactory? http) : IDisposable
    {
        public IAmazonDynamoDB Client => client;

        public void Dispose()
        {
            client.Dispose();
            http?.Dispose();
        }
    }
}
