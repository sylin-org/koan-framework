using Koan.Storage.Abstractions;
using Koan.Storage.Streams;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Logging;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Minio;
using Minio.DataModel.Args;
using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Mime;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Koan.Storage.Connector.S3;

/// <summary>
/// S3-compatible storage provider using the MinIO .NET SDK.
///
/// Speaks path-style Signature Version 4 S3 to Amazon S3, the AWS Emulator, and S3-compatible stores. Every call goes
/// through the store's node: the SDK is built on the handler of the node's bound client (<see cref="AdapterNode.Http"/>)
/// and rebuilt when the node rebinds, and the ranged read and the Moss presign call are sent on that client.
/// </summary>
[ProviderPriority(0)]
public sealed class S3StorageProvider : IBlobStore, IRangedRead, IServerSideCopy, IListOperations, IPresignOperations,
    IContainerProvisioning, IAdapterProbe, IDisposable
{
    private readonly IOptions<S3StorageOptions> _options;
    private readonly AdapterGraph _graph;
    private readonly ILogger<S3StorageProvider>? _logger;
    private readonly object _clientGate = new();
    // The SDK client and the node client it was built from; the one it replaced stays open until the next rebinding, so
    // a call already in flight on it completes (the graph keeps the retired AdapterHttp open as long).
    private (AdapterHttp From, IMinioClient Client)? _sdk;
    private IMinioClient? _retired;
    private AdapterHttp? _probe;
    private bool _disposed;
    private StorageNames? _names;

    private static readonly FailureMap NativeFailures = new FailureMap()
        .For<Minio.Exceptions.ObjectNotFoundException>(AdapterFailureKind.NotFound)
        .For<Minio.Exceptions.BucketNotFoundException>(AdapterFailureKind.NotFound);

    /// <summary>What the store's statuses mean on its own HTTP calls (the ranged read).</summary>
    private static readonly FailureMap HttpFailures = new(
        ("404", AdapterFailureKind.NotFound),
        ("416", StorageFailures.RangeNotSatisfiable));

    public S3StorageProvider(
        IOptions<S3StorageOptions> options,
        AdapterGraph graph,
        ILogger<S3StorageProvider>? logger = null)
    {
        _options = options;
        _graph = graph;
        _logger = logger;
    }

    public string Name => Infrastructure.S3StorageConstants.ProviderName;
    public StorageProviderPlacement Placement => StorageProviderPlacement.Remote;

    /// <summary>
    /// A bucket name is global, so every container carries the application's namespace: <see cref="S3StorageOptions.BucketPrefix"/>,
    /// else the application identity's code. Bucket names are 3 to 63 lowercase letters, digits and hyphens.
    /// </summary>
    /// <remarks>Read once, when the layer first names a container, after the host has its identity.</remarks>
    public StorageNames Names => _names ??= new StorageNames
    {
        Keys = StorageNames.Default.Keys with { Casing = _options.Value.KeyCasing },
        Containers = new()
        {
            MinBytes = 3,
            MaxBytes = 63,
            Casing = StorageNameCasing.Lower,
            Only = "abcdefghijklmnopqrstuvwxyz0123456789-"
        },
        Namespace = Namespace()
    };

    /// <inheritdoc />
    public FailureMap Failures => NativeFailures;

    /// <summary>Signature Version 4 signs for at least one second.</summary>
    public TimeSpan MinExpiry => TimeSpan.FromSeconds(1);

    /// <summary>Signature Version 4 signs for at most seven days.</summary>
    public TimeSpan MaxExpiry => TimeSpan.FromSeconds(Infrastructure.S3StorageConstants.Defaults.MaxPresignSeconds);

    public async Task<WrittenObject> Write(ContainerName container, ObjectKey key, HashedContent content, string? contentType, CancellationToken ct = default)
    {
        var (_, client) = await Bound(ct).ConfigureAwait(false);

        // A length stated ahead is one PUT; an unknown one is a multipart upload.
        var args = new PutObjectArgs()
            .WithBucket(container.Value)
            .WithObject(key.Value)
            .WithStreamData(content)
            .WithObjectSize(content.Expected ?? -1)
            .WithContentType(contentType ?? Infrastructure.S3StorageConstants.Defaults.ContentType)
            .WithHeaders(new Dictionary<string, string>
            {
                // The key as the caller gave it, before the store's casing (escaped: S3 metadata is US-ASCII).
                [Infrastructure.S3StorageConstants.GivenNameMetadata] = Uri.EscapeDataString(key.Given)
            });

        // The PUT answers the entity tag, unquoted as Head states it; S3 states no last change on a PUT.
        var written = await client.PutObjectAsync(args, ct).ConfigureAwait(false);
        return new WrittenObject(string.IsNullOrEmpty(written?.Etag) ? null : written.Etag.Trim('"'), null);
    }

    public async Task<Stream> OpenRead(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        var (_, client) = await Bound(ct).ConfigureAwait(false);

        // The SDK hands the body to a callback; the layer's bridge turns it into a stream with bounded memory.
        return await BlobStreams.FromCallback(
            (callback, token) => client.GetObjectAsync(
                new GetObjectArgs()
                    .WithBucket(container.Value)
                    .WithObject(key.Value)
                    .WithCallbackStream(callback),
                token),
            ct).ConfigureAwait(false);
    }

    public async Task<(Stream Stream, long? Length)> OpenReadRange(ContainerName container, ObjectKey key, long from, long? to, CancellationToken ct = default)
    {
        var (http, client) = await Bound(ct).ConfigureAwait(false);

        // The SDK's ranged GetObject first sends a ranged HEAD and throws on the 206 that AWS answers it with (measured
        // against the AWS Emulator, STOR-0013). So the range is one GET on the node's client: signed locally as a
        // short-lived query-signed URL, never captured, with the Range header left to the server, which clamps the end,
        // reports the length and decides satisfiability. 404 and 416 reach the layer through the profile's map.
        var url = await client.PresignedGetObjectAsync(new PresignedGetObjectArgs()
            .WithBucket(container.Value)
            .WithObject(key.Value)
            .WithExpiry(Infrastructure.S3StorageConstants.Defaults.RangeReadPresignSeconds)).ConfigureAwait(false);

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
        request.Headers.Range = new RangeHeaderValue(from, to);

        var response = await http.Send(request, stream: true, neverCapture: true, ct: ct).ConfigureAwait(false);
        switch (response.StatusCode)
        {
            case HttpStatusCode.PartialContent:
            // A store that ignores Range for "everything" still returned exactly what was asked.
            case HttpStatusCode.OK when from == 0 && !to.HasValue:
                // The caller owns the stream; disposing it releases the connection.
                return (await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), response.Content.Headers.ContentLength);

            default:
                response.Dispose();
                throw new NotSupportedException(
                    $"The S3 endpoint answered a ranged read of '{key}' with {(int)response.StatusCode} instead of 206; " +
                    "this store does not support ranged reads.");
        }
    }

    public async Task<bool> Delete(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        var (_, client) = await Bound(ct).ConfigureAwait(false);

        // S3 answers DELETE with 204 whether or not the key existed, so "was there something to delete"
        // has to be asked first; a missing object fails the stat, which the layer reads as false. The answer is
        // advisory under concurrent writers, as it is on any store.
        await client.StatObjectAsync(new StatObjectArgs().WithBucket(container.Value).WithObject(key.Value), ct).ConfigureAwait(false);
        await client.RemoveObjectAsync(new RemoveObjectArgs().WithBucket(container.Value).WithObject(key.Value), ct).ConfigureAwait(false);
        return true;
    }

    public async Task<ObjectStat?> Head(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        var (_, client) = await Bound(ct).ConfigureAwait(false);
        var stat = await client.StatObjectAsync(new StatObjectArgs().WithBucket(container.Value).WithObject(key.Value), ct)
            .ConfigureAwait(false);
        return new ObjectStat(
            Length: stat.Size,
            ContentType: stat.ContentType,
            LastModified: stat.LastModified,
            ETag: stat.ETag
        );
    }

    public async Task<bool> Copy(ContainerName sourceContainer, ObjectKey sourceKey, ContainerName targetContainer, ObjectKey targetKey, CancellationToken ct = default)
    {
        var (_, client) = await Bound(ct).ConfigureAwait(false);
        var src = new CopySourceObjectArgs().WithBucket(sourceContainer.Value).WithObject(sourceKey.Value);
        var args = new CopyObjectArgs()
            .WithBucket(targetContainer.Value)
            .WithObject(targetKey.Value)
            .WithCopyObjectSource(src);

        await client.CopyObjectAsync(args, ct).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc />
    public string ConsentSetting
        => $"{Infrastructure.S3StorageConstants.Configuration.Section}:{Infrastructure.S3StorageConstants.Configuration.Keys.AllowProductionProvisioning}";

    /// <inheritdoc />
    public bool Consent => _options.Value.AllowProductionProvisioning;

    /// <inheritdoc />
    public async Task<bool> ContainerExists(ContainerName container, CancellationToken ct = default)
    {
        var (_, client) = await Bound(ct).ConfigureAwait(false);
        return await client.BucketExistsAsync(new BucketExistsArgs().WithBucket(container.Value), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task CreateContainer(ContainerName container, CancellationToken ct = default)
    {
        var (_, client) = await Bound(ct).ConfigureAwait(false);
        try
        {
            await client.MakeBucketAsync(new MakeBucketArgs().WithBucket(container.Value), ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Two hosts racing to create the same bucket: whoever lost still has what it needs.
            if (!await ContainerExists(container, ct).ConfigureAwait(false)) throw;
        }
    }

    /// <summary>
    /// The store's node: its route is the configured endpoint, a bare <c>host:port</c> taking its scheme from
    /// <see cref="S3StorageOptions.UseSsl"/>; its secret key the optional credential, which signs requests and is never
    /// sent; its HTTP the profile its own calls and the SDK's travel under.
    /// </summary>
    public NodeDeclaration Node
    {
        get
        {
            var options = _options.Value;
            return new NodeDeclaration(NodeId, "storage")
            {
                Owner = this,
                Route = RouteOf(options),
                Profile = new AdapterProfile
                {
                    Credential = CredentialResolver.Optional.FromOptions(
                        $"{Infrastructure.S3StorageConstants.Configuration.Section}:{Infrastructure.S3StorageConstants.Configuration.Keys.SecretKey}",
                        options.SecretKey),
                    Http = HttpOf(options)
                }
            };
        }
    }

    private string NodeId => $"storage:{Name}";

    // A scheme in the endpoint is the operator naming the transport, so it wins over UseSsl.
    private static string? RouteOf(S3StorageOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Endpoint)) return null;
        var endpoint = options.Endpoint.Trim().TrimEnd('/');
        return endpoint.Contains("://", StringComparison.Ordinal)
            ? endpoint
            : $"{(options.UseSsl ? Uri.UriSchemeHttps : Uri.UriSchemeHttp)}://{endpoint}";
    }

    private static HttpProfile HttpOf(S3StorageOptions options) => new()
    {
        Timeout = TimeSpan.FromSeconds(Infrastructure.S3StorageConstants.Defaults.RequestTimeoutSeconds),
        SecretQueryKeys = Infrastructure.S3StorageConstants.SignedQueryKeys,
        SecretHeaders = [Infrastructure.S3StorageConstants.SecurityTokenHeader],
        Failures = HttpFailures,
        // Private-CA trust (the AWS Emulator's ca.pem) widens who may sign the server certificate; it never turns
        // validation off.
        TrustedRoots = string.IsNullOrWhiteSpace(options.CaCertificatePath) ? null : options.CaCertificatePath
    };

    /// <summary>
    /// Asks the endpoint at <paramref name="route"/> to list its buckets, unsigned, once: any answer, an access refusal
    /// included, proves an S3 store is there; the reach tier then accepts the node with the keys it holds. Bounded only
    /// by <paramref name="ct"/>, so the wait runs on the clock that token was made on.
    /// </summary>
    public async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        try
        {
            var http = ProbeClient(route).At(new Uri(route));
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(route), "/"));
            using var response = await http.Send(request, RetryScope.Never, stream: true, neverCapture: true, ct: ct).ConfigureAwait(false);
            return ProbeResult.Reached($"The S3 endpoint answered ({(int)response.StatusCode}).");
        }
        catch (AdapterFailureException answered) when (answered.NativeCode is { } status && !ct.IsCancellationRequested)
        {
            return ProbeResult.Reached($"The S3 endpoint answered ({status}).");
        }
        catch (Exception error)
        {
            return ProbeResult.From(error,
                "Start the S3 store at this endpoint, or set Koan:Storage:Providers:S3:Endpoint to one that answers.");
        }
    }

    // The probe's own client: the store's HTTP profile without a credential or a retry, built once. It runs before the
    // node has bound a client, as discovery's probe does.
    private AdapterHttp ProbeClient(string route)
    {
        lock (_clientGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _probe ??= AdapterHttp.Create(
                HttpOf(_options.Value) with { Retry = RetrySchedule.None },
                new Uri(route),
                credential: null,
                _graph.Time);
        }
    }

    public async IAsyncEnumerable<ListedBlob> ListObjects(
        ContainerName container,
        string? prefix = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var (_, client) = await Bound(ct).ConfigureAwait(false);

        var args = new ListObjectsArgs()
            .WithBucket(container.Value)
            .WithRecursive(true);

        if (!string.IsNullOrEmpty(prefix))
            args = args.WithPrefix(prefix);

        await foreach (var item in ((MinioClient)client).ListObjectsEnumAsync(args, ct).WithCancellation(ct))
        {
            // The SDK leaves IsDir false for a zero-byte key ending in '/', which is how S3 consoles
            // materialize a folder; neither is an object an application stored.
            if (item.IsDir || item.Key.EndsWith('/')) continue;

            yield return new ListedBlob(
                Key: item.Key,
                Size: (long)item.Size,
                LastModified: item.LastModifiedDateTime ?? DateTimeOffset.MinValue,
                ETag: item.ETag
            );
        }
    }

    /// <summary>
    /// The node's client and the SDK built on its handler, once the node serves. The SDK is rebuilt when the node's
    /// client is another instance (its route or credential changed): the handler is taken from <c>node.Http</c> at use,
    /// and the node holds none of its own.
    /// </summary>
    private async ValueTask<(AdapterHttp Http, IMinioClient Client)> Bound(CancellationToken ct)
    {
        var node = _graph.Node(NodeId);
        await node.Ready(ct).ConfigureAwait(false);
        var http = node.Http ?? throw new InvalidOperationException(
            $"The node '{NodeId}' holds no client; the S3 store's profile declares HTTP.");

        lock (_clientGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_sdk is { } held && ReferenceEquals(held.From, http)) return held;

            var options = _options.Value;
            var route = http.Route;
            var builder = new MinioClient()
                .WithEndpoint(route.Authority)
                .WithSSL(route.Scheme == Uri.UriSchemeHttps)
                .WithRegion(options.Region)
                .WithHttpClient(new HttpClient(http.Handler()) { Timeout = Timeout.InfiniteTimeSpan }, disposeHttpClient: true);

            // Credentials come from explicit configuration, garden storage discovery, or an adopted emulator; the secret
            // key signs and is never sent.
            if (!string.IsNullOrWhiteSpace(options.AccessKey) && node.Credential is { } secret)
                builder = builder.WithCredentials(options.AccessKey, secret.Reveal());

            (_retired as IDisposable)?.Dispose();
            _retired = _sdk?.Client;
            var built = (http, builder.Build());
            _sdk = built;
            return built;
        }
    }

    private string? Namespace()
    {
        var prefix = _options.Value.BucketPrefix;
        if (!string.IsNullOrWhiteSpace(prefix)) return prefix;

        var appCode = Koan.Core.Hosting.App.AppHost.Identity.Code;
        return string.IsNullOrWhiteSpace(appCode) || appCode == Infrastructure.S3StorageConstants.Defaults.UnnamedApplicationCode
            ? null
            : appCode;
    }

    public async Task<Uri> PresignRead(ContainerName container, ObjectKey key, TimeSpan expiry, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(_options.Value.MossEndpoint))
            return await PresignViaMoss(container, key, "GET", expiry, null, ct).ConfigureAwait(false);

        var (_, client) = await Bound(ct).ConfigureAwait(false);
        var url = await client.PresignedGetObjectAsync(new PresignedGetObjectArgs()
            .WithBucket(container.Value)
            .WithObject(key.Value)
            .WithExpiry(Seconds(expiry))).ConfigureAwait(false);
        return new Uri(url);
    }

    public async Task<Uri> PresignWrite(ContainerName container, ObjectKey key, TimeSpan expiry, string? contentType = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(_options.Value.MossEndpoint))
            return await PresignViaMoss(container, key, "PUT", expiry, contentType, ct).ConfigureAwait(false);

        // The content type is deliberately not a signed header: a URL that only verifies when the uploader
        // repeats one exact header fails in browsers for reasons the caller cannot see.
        var (_, client) = await Bound(ct).ConfigureAwait(false);
        var url = await client.PresignedPutObjectAsync(new PresignedPutObjectArgs()
            .WithBucket(container.Value)
            .WithObject(key.Value)
            .WithExpiry(Seconds(expiry))).ConfigureAwait(false);
        return new Uri(url);
    }

    // The layer holds the expiry within MinExpiry and MaxExpiry; SigV4 counts whole seconds.
    private static int Seconds(TimeSpan expiry) => (int)Math.Ceiling(expiry.TotalSeconds);

    /// <summary>
    /// Sends a presign request to the Moss-native presign endpoint, on the node's client: never retried, never captured.
    /// POST {MossEndpoint}/api/v1/storage/s3/presign
    /// </summary>
    private async Task<Uri> PresignViaMoss(
        ContainerName container, ObjectKey key, string method, TimeSpan expiry,
        string? contentType, CancellationToken ct)
    {
        var mossEndpoint = _options.Value.MossEndpoint;
        ArgumentException.ThrowIfNullOrWhiteSpace(mossEndpoint);

        var (http, _) = await Bound(ct).ConfigureAwait(false);
        var bucket = container.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"{mossEndpoint.TrimEnd('/')}/api/v1/storage/s3/presign"))
        {
            Content = new ByteArrayContent(MossPresignBody(bucket, key.Value, method, expiry, contentType))
            {
                Headers = { ContentType = new MediaTypeHeaderValue(MediaTypeNames.Application.Json) { CharSet = Encoding.UTF8.WebName } }
            }
        };

        using var response = await http.Send(request, RetryScope.Never, neverCapture: true, ct: ct).ConfigureAwait(false);
        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(body, cancellationToken: ct).ConfigureAwait(false);

        // Expect response: { "url": "..." } or { "data": { "url": "..." } }
        var root = doc.RootElement;
        string? presignedUrl = null;

        if (root.TryGetProperty("url", out var urlProp))
        {
            presignedUrl = urlProp.GetString();
        }
        else if (root.TryGetProperty("data", out var dataProp) && dataProp.TryGetProperty("url", out var dataUrlProp))
        {
            presignedUrl = dataUrlProp.GetString();
        }

        if (string.IsNullOrWhiteSpace(presignedUrl))
        {
            throw new InvalidOperationException("Moss presign endpoint returned no URL.");
        }

        KoanLog.ServiceDebug(_logger, Infrastructure.S3StorageConstants.Logging.Request, "presigned",
            ("method", method),
            ("bucket", bucket),
            ("key", key.Value));
        return new Uri(presignedUrl);
    }

    /// <summary>
    /// The Moss presign request, written field by field so no serializer reflects over a type (NativeAOT):
    /// <c>{"bucket","key","method","expiry_seconds":&lt;int&gt;,"content_type":&lt;string or null&gt;}</c>, the exact shape the
    /// previous serializer-based body had, a missing content type included as JSON <c>null</c>.
    /// </summary>
    private static byte[] MossPresignBody(string bucket, string key, string method, TimeSpan expiry, string? contentType)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString(MossPresignFields.Bucket, bucket);
            json.WriteString(MossPresignFields.Key, key);
            json.WriteString(MossPresignFields.Method, method);
            json.WriteNumber(MossPresignFields.ExpirySeconds, (int)expiry.TotalSeconds);
            if (contentType is null) json.WriteNull(MossPresignFields.ContentType);
            else json.WriteString(MossPresignFields.ContentType, contentType);
            json.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Property names of the Moss presign request body.</summary>
    private static class MossPresignFields
    {
        public const string Bucket = "bucket";
        public const string Key = "key";
        public const string Method = "method";
        public const string ExpirySeconds = "expiry_seconds";
        public const string ContentType = "content_type";
    }

    public void Dispose()
    {
        IMinioClient? client, retired;
        AdapterHttp? probe;
        lock (_clientGate)
        {
            if (_disposed) return;
            _disposed = true;
            client = _sdk?.Client;
            retired = _retired;
            probe = _probe;
            _sdk = null;
            _retired = null;
            _probe = null;
        }

        (client as IDisposable)?.Dispose();
        (retired as IDisposable)?.Dispose();
        probe?.Dispose();
    }
}
