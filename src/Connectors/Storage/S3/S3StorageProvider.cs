using Koan.Aws.Shared;
using Koan.Storage.Abstractions;
using Koan.Storage.Abstractions.Capabilities;
using Koan.Core;
using Koan.Core.Capabilities;
using Koan.Core.Logging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Minio;
using Minio.DataModel.Args;
using MinioItem = Minio.DataModel.Item;
using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Pipelines;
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
public sealed class S3StorageProvider : IStorageProvider, IStatOperations, IServerSideCopy, IListOperations, IPresignOperations, IDisposable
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

    public void Describe(ICapabilities caps)
        => caps.Add(StorageCaps.SequentialRead)
            .Add(StorageCaps.Seek)
            .Add(StorageCaps.PresignedRead)
            .Add(StorageCaps.PresignedWrite)
            .Add(StorageCaps.ServerSideCopy)
            .Add(StorageCaps.Stat)
            .Add(StorageCaps.List);

    public async Task Write(string container, string key, Stream content, string? contentType, CancellationToken ct = default)
    {
        var client = GetClient();
        var bucket = ResolveBucket(container);

        long objectSize = -1;
        if (content.CanSeek)
        {
            try { objectSize = content.Length - content.Position; }
            catch (NotSupportedException) { objectSize = -1; }
        }

        await EnsureBucket(client, bucket, ct).ConfigureAwait(false);

        var args = new PutObjectArgs()
            .WithBucket(bucket)
            .WithObject(key)
            .WithStreamData(content)
            .WithObjectSize(objectSize)
            .WithContentType(contentType ?? Infrastructure.S3StorageConstants.Defaults.ContentType);

        await client.PutObjectAsync(args, ct);
    }

    public Task<Stream> OpenRead(string container, string key, CancellationToken ct = default)
    {
        var client = GetClient();
        var bucket = ResolveBucket(container);

        return OpenPipeStreamAsync(
            client,
            container,
            key,
            callback => new GetObjectArgs()
                .WithBucket(bucket)
                .WithObject(key)
                .WithCallbackStream(callback),
            ct);
    }

    public async Task<(Stream Stream, long? Length)> OpenReadRange(string container, string key, long? from, long? to, CancellationToken ct = default)
    {
        var client = GetClient();
        var bucket = ResolveBucket(container);

        long start = from ?? 0;
        if (start < 0) throw new ArgumentOutOfRangeException(nameof(from));
        if (to.HasValue && to.Value < start) throw new ArgumentOutOfRangeException(nameof(to));

        // The SDK's ranged GetObject first sends a ranged HEAD and throws on the 206 that AWS answers it
        // with (measured against the AWS Emulator, STOR-0013). So the range is one GET of our own: signed
        // locally as a short-lived query-signed URL, with the Range header left to the server, which also
        // clamps the end, reports the length, and decides satisfiability without a prior stat.
        var url = await client.PresignedGetObjectAsync(new PresignedGetObjectArgs()
            .WithBucket(bucket)
            .WithObject(key)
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

                case HttpStatusCode.NotFound:
                    throw new FileNotFoundException($"Object '{key}' not found in container '{container}'.", key);

                case HttpStatusCode.RequestedRangeNotSatisfiable:
                    // No byte of an empty object is addressable, so "all of it" arrives here as well.
                    if (start == 0 && !to.HasValue
                        && await Head(container, key, ct).ConfigureAwait(false) is { Length: 0 })
                    {
                        response.Dispose();
                        return (Stream.Null, 0);
                    }

                    throw new ArgumentOutOfRangeException(nameof(from));

                default:
                    // Authorization and connectivity failures surface; they are never reported as absence.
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

    private static async Task<Stream> OpenPipeStreamAsync(
        IMinioClient client,
        string container,
        string key,
        Func<Func<Stream, CancellationToken, Task>, GetObjectArgs> buildArgs,
        CancellationToken ct)
    {
        var pipe = new Pipe(new PipeOptions(
            pauseWriterThreshold: 256 * 1024,
            resumeWriterThreshold: 128 * 1024,
            useSynchronizationContext: false));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var producerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var args = buildArgs(async (source, token) =>
        {
            ready.TrySetResult();
            while (true)
            {
                var memory = pipe.Writer.GetMemory(64 * 1024);
                var read = await source.ReadAsync(memory, token).ConfigureAwait(false);
                if (read == 0) break;
                pipe.Writer.Advance(read);
                var flush = await pipe.Writer.FlushAsync(token).ConfigureAwait(false);
                if (flush.IsCanceled || flush.IsCompleted) break;
            }
        });

        var producerTask = PumpAsync(client, args, container, key, pipe.Writer, ready, producerCts.Token);

        try
        {
            await ready.Task.ConfigureAwait(false);
        }
        catch
        {
            try { producerCts.Cancel(); } catch { }
            await pipe.Reader.CompleteAsync().ConfigureAwait(false);
            try { await producerTask.ConfigureAwait(false); } catch { }
            producerCts.Dispose();
            throw;
        }

        return new S3PipeReadStream(pipe.Reader, producerTask, producerCts);
    }

    private static async Task PumpAsync(
        IMinioClient client,
        GetObjectArgs args,
        string container,
        string key,
        PipeWriter writer,
        TaskCompletionSource ready,
        CancellationToken producerCt)
    {
        try
        {
            await client.GetObjectAsync(args, producerCt).ConfigureAwait(false);
            await writer.CompleteAsync().ConfigureAwait(false);
            ready.TrySetResult();
        }
        catch (Minio.Exceptions.BucketNotFoundException)
        {
            var notFound = new FileNotFoundException($"Container '{container}' does not exist.", key);
            await writer.CompleteAsync(notFound).ConfigureAwait(false);
            ready.TrySetException(notFound);
        }
        catch (Minio.Exceptions.ObjectNotFoundException)
        {
            var notFound = new FileNotFoundException($"Object '{key}' not found in container '{container}'.", key);
            await writer.CompleteAsync(notFound).ConfigureAwait(false);
            ready.TrySetException(notFound);
        }
        catch (OperationCanceledException oce) when (producerCt.IsCancellationRequested)
        {
            await writer.CompleteAsync(oce).ConfigureAwait(false);
            ready.TrySetCanceled(oce.CancellationToken);
        }
        catch (Exception ex)
        {
            await writer.CompleteAsync(ex).ConfigureAwait(false);
            ready.TrySetException(ex);
        }
    }

    private sealed class S3PipeReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly Task _producerTask;
        private readonly CancellationTokenSource _producerCts;
        private int _disposed;

        public S3PipeReadStream(PipeReader reader, Task producerTask, CancellationTokenSource producerCts)
        {
            _inner = reader.AsStream(leaveOpen: false);
            _producerTask = producerTask;
            _producerCts = producerCts;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => _inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => _inner.ReadAsync(buffer, offset, count, cancellationToken);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => _inner.ReadAsync(buffer, cancellationToken);

        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
            => _inner.CopyToAsync(destination, bufferSize, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                try { _producerCts.Cancel(); } catch { }
                _inner.Dispose();
                try { _producerTask.GetAwaiter().GetResult(); } catch { }
                _producerCts.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            try { _producerCts.Cancel(); } catch { }
            await _inner.DisposeAsync().ConfigureAwait(false);
            try { await _producerTask.ConfigureAwait(false); } catch { }
            _producerCts.Dispose();
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async Task<bool> Delete(string container, string key, CancellationToken ct = default)
    {
        var client = GetClient();
        var bucket = ResolveBucket(container);

        // S3 answers DELETE with 204 whether or not the key existed, so "was there something to delete"
        // has to be asked first. The answer is advisory under concurrent writers, as it is on any store.
        if (await Head(container, key, ct).ConfigureAwait(false) is null) return false;

        try
        {
            var args = new RemoveObjectArgs().WithBucket(bucket).WithObject(key);
            await client.RemoveObjectAsync(args, ct).ConfigureAwait(false);
            return true;
        }
        catch (Minio.Exceptions.ObjectNotFoundException)
        {
            return false;
        }
        catch (Minio.Exceptions.BucketNotFoundException)
        {
            return false;
        }
    }

    public async Task<bool> Exists(string container, string key, CancellationToken ct = default)
    {
        // Head already reports a missing bucket or object as absence; connectivity and authorization
        // failures surface instead of being reported as "not there".
        return await Head(container, key, ct).ConfigureAwait(false) is not null;
    }

    public async Task<ObjectStat?> Head(string container, string key, CancellationToken ct = default)
    {
        var client = GetClient();
        var bucket = ResolveBucket(container);

        try
        {
            var args = new StatObjectArgs().WithBucket(bucket).WithObject(key);
            var stat = await client.StatObjectAsync(args, ct);
            return new ObjectStat(
                Length: stat.Size,
                ContentType: stat.ContentType,
                LastModified: stat.LastModified,
                ETag: stat.ETag
            );
        }
        catch (Minio.Exceptions.ObjectNotFoundException)
        {
            return null;
        }
        catch (Minio.Exceptions.BucketNotFoundException)
        {
            return null;
        }
    }

    public async Task<bool> Copy(string sourceContainer, string sourceKey, string targetContainer, string targetKey, CancellationToken ct = default)
    {
        var client = GetClient();
        var srcBucket = ResolveBucket(sourceContainer);
        var dstBucket = ResolveBucket(targetContainer);

        var src = new CopySourceObjectArgs().WithBucket(srcBucket).WithObject(sourceKey);
        var args = new CopyObjectArgs()
            .WithBucket(dstBucket)
            .WithObject(targetKey)
            .WithCopyObjectSource(src);

        await EnsureBucket(client, dstBucket, ct).ConfigureAwait(false);

        try
        {
            await client.CopyObjectAsync(args, ct).ConfigureAwait(false);
            return true;
        }
        catch (Minio.Exceptions.ObjectNotFoundException)
        {
            return false;
        }
        catch (Minio.Exceptions.BucketNotFoundException)
        {
            return false;
        }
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
        string container,
        string? prefix = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var client = GetClient();
        var bucket = ResolveBucket(container);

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

    private string ResolveBucket(string container)
    {
        var prefix = _options.Value.BucketPrefix;

        // Lazy resolve: if configurator ran before AppHost.Identity was populated,
        // BucketPrefix may be the default. Re-check at request time.
        if (string.IsNullOrWhiteSpace(prefix))
        {
            var appCode = Koan.Core.Hosting.App.AppHost.Identity.Code;
            if (!string.IsNullOrWhiteSpace(appCode) && appCode != Infrastructure.S3StorageConstants.Defaults.UnnamedApplicationCode)
            {
                prefix = appCode;
                _options.Value.BucketPrefix = prefix;
            }
        }

        if (string.IsNullOrWhiteSpace(prefix))
            return container;
        return $"{prefix}-{container}";
    }

    public async Task<Uri> PresignRead(string container, string key, TimeSpan expiry, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(_options.Value.MossEndpoint))
            return await PresignViaMoss(container, key, "GET", expiry, null, ct).ConfigureAwait(false);

        var url = await GetClient().PresignedGetObjectAsync(new PresignedGetObjectArgs()
            .WithBucket(ResolveBucket(container))
            .WithObject(key)
            .WithExpiry(PresignSeconds(expiry))).ConfigureAwait(false);
        return new Uri(url);
    }

    public async Task<Uri> PresignWrite(string container, string key, TimeSpan expiry, string? contentType = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(_options.Value.MossEndpoint))
            return await PresignViaMoss(container, key, "PUT", expiry, contentType, ct).ConfigureAwait(false);

        // The content type is deliberately not a signed header: a URL that only verifies when the uploader
        // repeats one exact header fails in browsers for reasons the caller cannot see.
        var url = await GetClient().PresignedPutObjectAsync(new PresignedPutObjectArgs()
            .WithBucket(ResolveBucket(container))
            .WithObject(key)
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
        string container, string key, string method, TimeSpan expiry,
        string? contentType, CancellationToken ct)
    {
        var mossEndpoint = _options.Value.MossEndpoint;
        ArgumentException.ThrowIfNullOrWhiteSpace(mossEndpoint);

        var bucket = ResolveBucket(container);
        var url = $"{mossEndpoint.TrimEnd('/')}/api/v1/storage/s3/presign";

        using var body = new ByteArrayContent(MossPresignBody(bucket, key, method, expiry, contentType));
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
            ("key", key));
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
