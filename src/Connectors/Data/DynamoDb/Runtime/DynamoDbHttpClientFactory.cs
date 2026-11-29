using Amazon.Runtime;
using Koan.Aws.Shared;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// Routes the SDK's HTTPS through <see cref="AwsPrivateTrust"/>: system trust stays authoritative and the
/// configured PEM root (the AWS Emulator's per-run <c>ca.pem</c>) is trusted in addition. .NET does not read
/// <c>AWS_CA_BUNDLE</c>, so trust has to be configured in code. One pooled handler is shared by every
/// <see cref="HttpClient"/> the SDK asks for; each client is a thin wrapper that does not own the handler, so
/// whatever the SDK configures on a client it receives cannot disturb another. The SDK neither caches nor
/// disposes them; the client manager disposes the handler with the SDK client.
/// </summary>
internal sealed class DynamoDbHttpClientFactory : HttpClientFactory, IDisposable
{
    private readonly Lazy<SocketsHttpHandler> _handler;

    public DynamoDbHttpClientFactory(string caCertificatePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caCertificatePath);
        CaCertificatePath = caCertificatePath;
        _handler = new Lazy<SocketsHttpHandler>(
            () => AwsPrivateTrust.CreateHandler(caCertificatePath),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public string CaCertificatePath { get; }

    public override HttpClient CreateHttpClient(IClientConfig clientConfig) =>
        new(_handler.Value, disposeHandler: false);

    public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;

    public override bool DisposeHttpClientsAfterUse(IClientConfig clientConfig) => false;

    public void Dispose()
    {
        if (_handler.IsValueCreated) _handler.Value.Dispose();
    }
}
