using Koan.Aws.Shared;
using Koan.Storage.Abstractions;
using Koan.Storage.Streams;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Logging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Minio;
using Minio.DataModel.Args;
using MinioItem = Minio.DataModel.Item;
using System.Buffers;
using System.Collections.Concurrent;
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
/// Speaks path-style Signature Version 4 S3 to Amazon S3, the AWS Emulator, and S3-compatible stores.
/// </summary>
[ProviderPriority(0)]
public sealed class S3StorageProvider : IBlobStore, IRangedRead, IServerSideCopy, IListOperations, IPresignOperations, IDisposable
{
    private readonly IOptions<S3StorageOptions> _options;
    private readonly ILogger<S3StorageProvider>? _logger;
    private readonly HttpClient _presignHttpClient;
    private readonly object _clientGate = new();
    private readonly ConcurrentDictionary<string, Lazy<Task>> _ensuredBuckets = new(StringComparer.Ordinal);

    // Shared work (one bucket creation awaited by every concurrent writer) belongs to the provider, not to whichever
    // caller happened to start it; it stops only when the provider is disposed.
    private readonly CancellationTokenSource _lifetime = new();
    private IMinioClient? _client;
    private HttpClient? _dataClient;
    private bool _disposed;
    private StorageNames? _names;

    private static readonly FailureMap NativeFailures = new FailureMap()
        .For<Minio.Exceptions.ObjectNotFoundException>(AdapterFailureKind.NotFound)
        .For<Minio.Exceptions.BucketNotFoundException>(AdapterFailureKind.NotFound)
        .For<HttpRequestException>(
            static failure => failure.StatusCode is { } status ? [((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture)] : [],
            ("404", AdapterFailureKind.NotFound),
            ("416", StorageFailures.RangeNotSatisfiable));

    public S3StorageProvider(
        IOptions<S3StorageOptions> options,
        ILogger<S3StorageProvider>? logger = null)
    {
        _options = options;
        _logger = logger;
        _presignHttpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(Infrastructure.S3StorageConstants.Defaults.MossPresignTimeoutSeconds)
        };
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
        Keys = new() { MaxBytes = 1024 },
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

    public async Task Write(ContainerName container, ObjectKey key, Stream content, string? contentType, CancellationToken ct = default)
    {
        var client = GetClient();
        var bucket = container.Value;

        long objectSize = -1;
        if (content.CanSeek)
        {
            try { objectSize = content.Length - content.Position; }
            catch (NotSupportedException) { objectSize = -1; }
        }

        await EnsureBucket(client, bucket, ct).ConfigureAwait(false);

        var args = new PutObjectArgs()
            .WithBucket(bucket)
            .WithObject(key.Value)
            .WithStreamData(content)
            .WithObjectSize(objectSize)
            .WithContentType(contentType ?? Infrastructure.S3StorageConstants.Defaults.ContentType);

        await client.PutObjectAsync(args, ct);
    }

    public Task<Stream> OpenRead(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        var client = GetClient();
        var bucket = container.Value;

        // The SDK hands the body to a callback; the layer's bridge turns it into a stream with bounded memory.
        return BlobStreams.FromCallback(
            (callback, token) => client.GetObjectAsync(
                new GetObjectArgs()
                    .WithBucket(bucket)
                    .WithObject(key.Value)
                    .WithCallbackStream(callback),
                token),
            ct);
    }

    public async Task<(Stream Stream, long? Length)> OpenReadRange(ContainerName container, ObjectKey key, long from, long? to, CancellationToken ct = default)
    {
        var client = GetClient();
        var bucket = container.Value;

        long start = from;

        // The SDK's ranged GetObject first sends a ranged HEAD and throws on the 206 that AWS answers it
        // with (measured against the AWS Emulator, STOR-0013). So the range is one GET of our own: signed
        // locally as a short-lived query-signed URL, with the Range header left to the server, which also
        // clamps the end, reports the length, and decides satisfiability without a prior stat.
        var url = await client.PresignedGetObjectAsync(new PresignedGetObjectArgs()
            .WithBucket(bucket)
            .WithObject(key.Value)
            .WithExpiry(Infrastructure.S3StorageConstants.Defaults.RangeReadPresignSeconds)).ConfigureAwait(false);

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(start, to);

        var response = await DataClient().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        try
        {
            switch (response.StatusCode)
            {
                case HttpStatusCode.PartialContent:
                    // The caller owns the stream; disposing it releases the connection.
                    return (await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), response.Content.Headers.ContentLength);

                case HttpStatusCode.OK when start == 0 && !to.HasValue:
                    // A store that ignores Range for "everything" still returned exactly what was asked.
                    return (await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), response.Content.Headers.ContentLength);

                case HttpStatusCode.OK:
                    throw new NotSupportedException(
                        $"The S3 endpoint ignored the Range header for '{key}' and returned the whole object; " +
                        "this store does not support ranged reads.");

                default:
                    // 404 and 416 (no byte of the range, an empty object's included) carry their status to the
                    // failure map; the layer gives them their meaning. Nothing else is reported as absence.
                    response.EnsureSuccessStatusCode();
                    throw new HttpRequestException(
                        $"Unexpected S3 response {(int)response.StatusCode} to a ranged read of '{key}'.",
                        null,
                        response.StatusCode);
            }
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    public async Task<bool> Delete(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        var client = GetClient();
        var bucket = container.Value;

        // S3 answers DELETE with 204 whether or not the key existed, so "was there something to delete"
        // has to be asked first; a missing object fails the stat, which the layer reads as false. The answer is
        // advisory under concurrent writers, as it is on any store.
        await client.StatObjectAsync(new StatObjectArgs().WithBucket(bucket).WithObject(key.Value), ct).ConfigureAwait(false);
        await client.RemoveObjectAsync(new RemoveObjectArgs().WithBucket(bucket).WithObject(key.Value), ct).ConfigureAwait(false);
        return true;
    }

    public async Task<ObjectStat?> Head(ContainerName container, ObjectKey key, CancellationToken ct = default)
    {
        var client = GetClient();
        var bucket = container.Value;

        var args = new StatObjectArgs().WithBucket(bucket).WithObject(key.Value);
        var stat = await client.StatObjectAsync(args, ct);
        return new ObjectStat(
            Length: stat.Size,
            ContentType: stat.ContentType,
            LastModified: stat.LastModified,
            ETag: stat.ETag
        );
    }

    public async Task<bool> Copy(ContainerName sourceContainer, ObjectKey sourceKey, ContainerName targetContainer, ObjectKey targetKey, CancellationToken ct = default)
    {
        var client = GetClient();
        var srcBucket = sourceContainer.Value;
        var dstBucket = targetContainer.Value;

        var src = new CopySourceObjectArgs().WithBucket(srcBucket).WithObject(sourceKey.Value);
        var args = new CopyObjectArgs()
            .WithBucket(dstBucket)
            .WithObject(targetKey.Value)
            .WithCopyObjectSource(src);

        await EnsureBucket(client, dstBucket, ct).ConfigureAwait(false);

        await client.CopyObjectAsync(args, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Creates <paramref name="bucket"/> once per provider lifetime when <see cref="S3StorageOptions.AutoCreateBuckets"/>
    /// is on. Off by default: on a real account a missing bucket is a deployment error worth seeing.
    /// </summary>
    /// <remarks>
    /// Concurrent writers share one attempt, started exactly once. No single caller can cancel it: each caller's
    /// <paramref name="ct"/> abandons only that caller's wait. A failed attempt forgets itself before any caller
    /// observes the failure, so the next write asks again instead of replaying it.
    /// </remarks>
    private Task EnsureBucket(IMinioClient client, string bucket, CancellationToken ct)
    {
        if (!_options.Value.AutoCreateBuckets) return Task.CompletedTask;

        // GetOrAdd may build a losing Lazy under a race, but only the stored one is ever started.
        var attempt = _ensuredBuckets.GetOrAdd(bucket, name => NewBucketAttempt(client, name));
        return attempt.Value.WaitAsync(ct);
    }

    private Lazy<Task> NewBucketAttempt(IMinioClient client, string bucket)
    {
        Lazy<Task>? attempt = null;
        attempt = new Lazy<Task>(
            () => CreateBucketOrForget(client, bucket, attempt!),
            LazyThreadSafetyMode.ExecutionAndPublication);
        return attempt;
    }

    private async Task CreateBucketOrForget(IMinioClient client, string bucket, Lazy<Task> attempt)
    {
        try
        {
            await CreateBucketIfMissing(client, bucket, _lifetime.Token).ConfigureAwait(false);
        }
        catch
        {
            // Evicted before the failure completes this task, so no caller can see it and still find it cached.
            // Compare-and-remove: a newer attempt stored under the same bucket is never evicted by this one.
            _ensuredBuckets.TryRemove(new KeyValuePair<string, Lazy<Task>>(bucket, attempt));
            throw;
        }
    }

    private static async Task CreateBucketIfMissing(IMinioClient client, string bucket, CancellationToken ct)
    {
        if (await client.BucketExistsAsync(new BucketExistsArgs().WithBucket(bucket), ct).ConfigureAwait(false)) return;

        try
        {
            await client.MakeBucketAsync(new MakeBucketArgs().WithBucket(bucket), ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Two hosts racing to create the same bucket: whoever lost still has what it needs.
            if (!await client.BucketExistsAsync(new BucketExistsArgs().WithBucket(bucket), ct).ConfigureAwait(false)) throw;
        }
    }

    public async IAsyncEnumerable<StorageObjectInfo> ListObjects(
        ContainerName container,
        string? prefix = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var client = GetClient();
        var bucket = container.Value;

        var args = new ListObjectsArgs()
            .WithBucket(bucket)
            .WithRecursive(true);

        if (!string.IsNullOrEmpty(prefix))
            args = args.WithPrefix(prefix);

        await foreach (var item in ((MinioClient)client).ListObjectsEnumAsync(args, ct).WithCancellation(ct))
        {
            // The SDK leaves IsDir false for a zero-byte key ending in '/', which is how S3 consoles
            // materialize a folder; neither is an object an application stored.
            if (item.IsDir || item.Key.EndsWith('/')) continue;

            yield return new StorageObjectInfo(
                Key: item.Key,
                Size: (long)item.Size,
                LastModified: item.LastModifiedDateTime ?? DateTimeOffset.MinValue,
                ContentType: null,
                ETag: item.ETag
            );
        }
    }

    private IMinioClient GetClient()
    {
        lock (_clientGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_client is not null) return _client;

            BuildClient();
            if (_client is not null) return _client;

            throw new InvalidOperationException(
                "S3 endpoint not resolved. Set Koan:Storage:Providers:S3:Endpoint explicitly, or start a local " +
                "AWS Emulator and leave Koan:Storage:Providers:S3:DiscoverEmulator on outside Production.");
        }
    }

    private HttpClient DataClient()
    {
        lock (_clientGate)
        {
            GetClient();
            return _dataClient!;
        }
    }

    private void BuildClient()
    {
        var opts = _options.Value;
        if (string.IsNullOrWhiteSpace(opts.Endpoint)) return;

        var (authority, secure) = ResolveEndpoint(opts.Endpoint, opts.UseSsl);

        // Private-CA trust (the AWS Emulator's ca.pem) widens who may sign the server certificate; it
        // never turns validation off.
        var handler = new S3DiagnosticHandler(_logger, AwsPrivateTrust.CreateHandler(opts.CaCertificatePath));
        var httpClient = new HttpClient(handler);

        var builder = new MinioClient()
            .WithEndpoint(authority)
            .WithHttpClient(httpClient);

        // Credentials come from explicit configuration, garden storage discovery, or an adopted emulator.
        if (!string.IsNullOrWhiteSpace(opts.AccessKey) && !string.IsNullOrWhiteSpace(opts.SecretKey))
        {
            builder = builder.WithCredentials(opts.AccessKey, opts.SecretKey);
        }

        builder = builder.WithSSL(secure);

        builder = builder.WithRegion(opts.Region);

        _client = builder.Build();

        // Ranged reads carry a signature in the query string, so they travel on a client the request
        // logger does not see.
        _dataClient = new HttpClient(AwsPrivateTrust.CreateHandler(opts.CaCertificatePath));
    }

    /// <summary>
    /// Splits a configured endpoint into the <c>host[:port]</c> authority the SDK expects and the TLS
    /// decision. A scheme in the endpoint is the operator saying which transport to use, so it wins over
    /// <see cref="S3StorageOptions.UseSsl"/>.
    /// </summary>
    internal static (string Authority, bool Secure) ResolveEndpoint(string endpoint, bool useSsl)
    {
        var trimmed = endpoint.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal)
            && Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return (uri.Authority, uri.Scheme == Uri.UriSchemeHttps);
        }

        return (trimmed.TrimEnd('/'), useSsl);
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

        var url = await GetClient().PresignedGetObjectAsync(new PresignedGetObjectArgs()
            .WithBucket(container.Value)
            .WithObject(key.Value)
            .WithExpiry(PresignSeconds(expiry))).ConfigureAwait(false);
        return new Uri(url);
    }

    public async Task<Uri> PresignWrite(ContainerName container, ObjectKey key, TimeSpan expiry, string? contentType = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(_options.Value.MossEndpoint))
            return await PresignViaMoss(container, key, "PUT", expiry, contentType, ct).ConfigureAwait(false);

        // The content type is deliberately not a signed header: a URL that only verifies when the uploader
        // repeats one exact header fails in browsers for reasons the caller cannot see.
        var url = await GetClient().PresignedPutObjectAsync(new PresignedPutObjectArgs()
            .WithBucket(container.Value)
            .WithObject(key.Value)
            .WithExpiry(PresignSeconds(expiry))).ConfigureAwait(false);
        return new Uri(url);
    }

    /// <summary>
    /// Signature Version 4 accepts one second to seven days. Out-of-range requests are refused here, by
    /// name, rather than producing a URL the service will reject later.
    /// </summary>
    private static int PresignSeconds(TimeSpan expiry)
    {
        var seconds = (long)Math.Ceiling(expiry.TotalSeconds);
        if (seconds < 1 || seconds > Infrastructure.S3StorageConstants.Defaults.MaxPresignSeconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expiry),
                expiry,
                "An S3 presigned URL must be valid for between one second and seven days.");
        }

        return (int)seconds;
    }

    /// <summary>
    /// Sends a presign request to the Moss-native presign endpoint.
    /// POST {MossEndpoint}/api/v1/storage/s3/presign
    /// </summary>
    private async Task<Uri> PresignViaMoss(
        ContainerName container, ObjectKey key, string method, TimeSpan expiry,
        string? contentType, CancellationToken ct)
    {
        var mossEndpoint = _options.Value.MossEndpoint;
        ArgumentException.ThrowIfNullOrWhiteSpace(mossEndpoint);

        var bucket = container.Value;
        var url = $"{mossEndpoint.TrimEnd('/')}/api/v1/storage/s3/presign";

        using var body = new ByteArrayContent(MossPresignBody(bucket, key.Value, method, expiry, contentType));
        body.Headers.ContentType = new MediaTypeHeaderValue(MediaTypeNames.Application.Json) { CharSet = Encoding.UTF8.WebName };

        using var response = await _presignHttpClient.PostAsync(url, body, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);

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
        IMinioClient? client;
        HttpClient? dataClient;
        lock (_clientGate)
        {
            if (_disposed) return;
            _disposed = true;
            client = _client;
            dataClient = _dataClient;
            _client = null;
            _dataClient = null;
        }

        _lifetime.Cancel();
        _lifetime.Dispose();
        (client as IDisposable)?.Dispose();
        _presignHttpClient.Dispose();
        dataClient?.Dispose();
    }
}

/// <summary>
/// Diagnostic HTTP handler that logs request/response details for S3 troubleshooting.
/// </summary>
internal sealed class S3DiagnosticHandler : DelegatingHandler
{
    private const int MaxErrorBodyBytes = 4096;
    private readonly ILogger? _logger;

    public S3DiagnosticHandler(ILogger? logger, HttpMessageHandler inner) : base(inner)
    {
        _logger = logger;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        KoanLog.ServiceDebug(_logger, Infrastructure.S3StorageConstants.Logging.Request, "sending",
            ("method", request.Method.Method),
            ("uri", request.RequestUri));

        var response = await base.SendAsync(request, ct);

        if (!response.IsSuccessStatusCode)
        {
            var body = await ReadBoundedErrorBody(response, ct).ConfigureAwait(false);
            KoanLog.ServiceWarning(_logger, Infrastructure.S3StorageConstants.Logging.Request, "failed",
                ("status", (int)response.StatusCode),
                ("method", request.Method.Method),
                ("uri", request.RequestUri),
                ("body", body));
        }
        else
        {
            KoanLog.ServiceDebug(_logger, Infrastructure.S3StorageConstants.Logging.Request, "complete",
                ("status", (int)response.StatusCode),
                ("method", request.Method.Method),
                ("uri", request.RequestUri));
        }

        return response;
    }

    private static async Task<string> ReadBoundedErrorBody(HttpResponseMessage response, CancellationToken ct)
    {
        var content = response.Content;
        if (content is null) return string.Empty;

        var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[MaxErrorBodyBytes];
        var totalRead = 0;
        var reachedEnd = false;
        while (totalRead < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), ct).ConfigureAwait(false);
            if (read == 0)
            {
                reachedEnd = true;
                break;
            }
            totalRead += read;
        }

        // Preserve response.Content for downstream SDK error parsers (e.g. Minio synchronous ReadAsStream).
        HttpContent replacement;
        if (reachedEnd)
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            replacement = totalRead == 0
                ? new ByteArrayContent([])
                : new ByteArrayContent(buffer, 0, totalRead);
            CopyContentHeaders(content, replacement);
            response.Content = replacement;
            content.Dispose();
        }
        else
        {
            replacement = new StreamContent(new PrefixedReadStream(buffer, totalRead, stream));
            CopyContentHeaders(content, replacement);
            response.Content = replacement;
        }

        return totalRead == 0 ? string.Empty : Encoding.UTF8.GetString(buffer, 0, totalRead);
    }

    private static void CopyContentHeaders(HttpContent source, HttpContent destination)
    {
        foreach (var header in source.Headers)
        {
            destination.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
    }

    private sealed class PrefixedReadStream(byte[] prefix, int prefixLength, Stream inner) : Stream
    {
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_offset < prefixLength)
            {
                var toCopy = Math.Min(count, prefixLength - _offset);
                Buffer.BlockCopy(prefix, _offset, buffer, offset, toCopy);
                _offset += toCopy;
                return toCopy;
            }
            return inner.Read(buffer, offset, count);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_offset < prefixLength)
            {
                var toCopy = Math.Min(buffer.Length, prefixLength - _offset);
                prefix.AsMemory(_offset, toCopy).CopyTo(buffer);
                _offset += toCopy;
                return ValueTask.FromResult(toCopy);
            }
            return inner.ReadAsync(buffer, cancellationToken);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
