using Koan.Storage.Abstractions;
using Koan.Storage.Abstractions.Capabilities;
using Koan.Core;
using Koan.Core.Capabilities;
using Koan.Core.Logging;
using Koan.ZenGarden;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Minio;
using Minio.DataModel.Args;
using MinioItem = Minio.DataModel.Item;
using System.IO.Pipelines;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Koan.Storage.Connector.S3;

/// <summary>
/// S3-compatible storage provider using the MinIO .NET SDK.
///
/// Supports standard S3 operations against any S3-compatible endpoint,
/// including Zen Garden's Moss S3 gateway.
///
/// Endpoint resolution: if no explicit endpoint is configured, resolves lazily
/// at first use via the connected Moss's S3 port catalog (ZenGarden.Client.BoundEndpoint).
/// Storage is a first-class garden concept — not an offering.
/// </summary>
[ProviderPriority(0)]
public sealed class S3StorageProvider : IStorageProvider, IStatOperations, IServerSideCopy, IListOperations, IPresignOperations, IDisposable
{
    private readonly IOptions<S3StorageOptions> _options;
    private readonly ILogger<S3StorageProvider>? _logger;
    private readonly IZenGardenClient? _zenGardenClient;
    private readonly HttpClient _presignHttpClient;
    private readonly object _clientGate = new();
    private IMinioClient? _client;

    public S3StorageProvider(
        IOptions<S3StorageOptions> options,
        ILogger<S3StorageProvider>? logger = null,
        IZenGardenClient? zenGardenClient = null)
    {
        _options = options;
        _logger = logger;
        _zenGardenClient = zenGardenClient;
        _presignHttpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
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

        // No EnsureBucketAsync — Moss auto-creates bucket directories on write.
        var args = new PutObjectArgs()
            .WithBucket(bucket)
            .WithObject(key)
            .WithStreamData(content)
            .WithObjectSize(objectSize)
            .WithContentType(contentType ?? "application/octet-stream");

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

        // Get total size first for range calculation
        Minio.DataModel.ObjectStat stat;
        try
        {
            var statArgs = new StatObjectArgs().WithBucket(bucket).WithObject(key);
            stat = await client.StatObjectAsync(statArgs, ct).ConfigureAwait(false);
        }
        catch (Minio.Exceptions.BucketNotFoundException)
        {
            throw new FileNotFoundException($"Container '{container}' does not exist.", key);
        }
        catch (Minio.Exceptions.ObjectNotFoundException)
        {
            throw new FileNotFoundException($"Object '{key}' not found in container '{container}'.", key);
        }

        long start = from ?? 0;
        if (stat.Size == 0 && start == 0 && !to.HasValue)
        {
            return (Stream.Null, 0);
        }

        long end = to.HasValue ? Math.Min(to.Value, stat.Size - 1) : stat.Size - 1;
        if (start < 0 || start >= stat.Size || end < start)
        {
            throw new ArgumentOutOfRangeException(nameof(from));
        }

        long length = end - start + 1;
        var stream = await OpenPipeStreamAsync(
            client,
            container,
            key,
            callback => new GetObjectArgs()
                .WithBucket(bucket)
                .WithObject(key)
                .WithOffsetAndLength(start, length)
                .WithCallbackStream(callback),
            ct).ConfigureAwait(false);
        return (stream, length);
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

        try
        {
            var args = new RemoveObjectArgs().WithBucket(bucket).WithObject(key);
            await client.RemoveObjectAsync(args, ct);
            return true;
        }
        catch (Minio.Exceptions.ObjectNotFoundException)
        {
            return false;
        }
    }

    public async Task<bool> Exists(string container, string key, CancellationToken ct = default)
    {
        try
        {
            var stat = await Head(container, key, ct);
            return stat is not null;
        }
        catch (Minio.Exceptions.BucketNotFoundException)
        {
            return false;
        }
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

        await client.CopyObjectAsync(args, ct);
        return true;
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
            if (item.IsDir) continue;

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
            if (_client is not null) return _client;

            BuildClient();
            if (_client is not null) return _client;

            if (TryResolveViaZenGarden())
            {
                BuildClient();
                if (_client is not null) return _client;
            }

            throw new InvalidOperationException(
                "S3 endpoint not resolved. Ensure Zen Garden is connected and a storage replica set is available, " +
                "or set Koan:Storage:Providers:S3:Endpoint explicitly.");
        }
    }

    /// <summary>
    /// Lazy two-hop endpoint resolution via the garden storage discovery API.
    ///
    /// 1. GET {bound_moss}/api/v1/garden/storage/{name} → which stone has it (instances)
    /// 2. GET {primary_stone}/api/v1/garden/storage/{name} → s3 block (endpoint, credentials)
    ///
    /// The s3 block is only present when the responding stone hosts the storage locally.
    /// The bound Moss acts as directory; the primary stone answers for itself.
    /// </summary>
    private bool TryResolveViaZenGarden()
    {
        var mossEndpoint = _zenGardenClient?.BoundEndpoint;
        if (string.IsNullOrWhiteSpace(mossEndpoint))
            return false;

        try
        {
            var replicaSet = _options.Value.ReplicaSet ?? "storage";
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var path = $"/api/v1/garden/storage/{Uri.EscapeDataString(replicaSet)}";

            // Hop 1: Ask bound Moss "who has this replica set?"
            var hop1 = QueryStorageDiscovery(http, mossEndpoint, path);
            if (hop1 is null) return false;

            // If the bound Moss has the s3 block, we're done (storage is local to bound Moss)
            if (TryExtractS3(hop1.Value, mossEndpoint))
                return true;

            // Find primary stone endpoint from instances
            var primaryEndpoint = FindPrimaryEndpoint(hop1.Value);
            if (primaryEndpoint is null || primaryEndpoint == mossEndpoint.TrimEnd('/'))
            {
                KoanLog.ServiceDebug(_logger, Infrastructure.S3StorageConstants.Logging.Discovery, "primary-unreachable",
                    ("replicaSet", replicaSet));
                return false;
            }

            // Hop 2: Ask the primary stone directly — it has the s3 block
            var hop2 = QueryStorageDiscovery(http, primaryEndpoint, path);
            if (hop2 is null) return false;

            return TryExtractS3(hop2.Value, primaryEndpoint);
        }
        catch (Exception ex)
        {
            KoanLog.ServiceDebug(_logger, Infrastructure.S3StorageConstants.Logging.Discovery, "failed",
                ("error", ex));
            return false;
        }
    }

    private static JsonElement? QueryStorageDiscovery(HttpClient http, string endpoint, string path)
    {
        var url = $"{endpoint.TrimEnd('/')}{path}";
        var response = http.GetAsync(url).GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode) return null;

        var json = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        return (root.TryGetProperty("data", out var data) ? data : root).Clone();
    }

    private bool TryExtractS3(JsonElement data, string stoneEndpoint)
    {
        if (!data.TryGetProperty("s3", out var s3))
            return false;

        var s3Endpoint = s3.TryGetProperty("endpoint", out var ep) ? ep.GetString() : null;
        var accessKey = s3.TryGetProperty("access_key", out var ak) ? ak.GetString() : null;
        var secretKey = s3.TryGetProperty("secret_key", out var sk) ? sk.GetString() : null;

        if (string.IsNullOrWhiteSpace(s3Endpoint))
            return false;

        var opts = _options.Value;
        opts.Endpoint = s3Endpoint;
        opts.MossEndpoint = stoneEndpoint;
        if (!string.IsNullOrWhiteSpace(accessKey)) opts.AccessKey = accessKey;
        if (!string.IsNullOrWhiteSpace(secretKey)) opts.SecretKey = secretKey;

        KoanLog.ServiceInfo(_logger, Infrastructure.S3StorageConstants.Logging.Discovery, "resolved",
            ("endpoint", s3Endpoint));
        return true;
    }

    private static string? FindPrimaryEndpoint(JsonElement data)
    {
        if (!data.TryGetProperty("instances", out var instances))
            return null;

        string? firstEndpoint = null;
        foreach (var instance in instances.EnumerateArray())
        {
            var ep = instance.TryGetProperty("endpoint", out var epProp) ? epProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(ep)) continue;

            firstEndpoint ??= ep;

            var role = instance.TryGetProperty("role", out var rp) ? rp.GetString() : null;
            if (string.Equals(role, "primary", StringComparison.OrdinalIgnoreCase))
                return ep;
        }
        return firstEndpoint;
    }

    private void BuildClient()
    {
        var opts = _options.Value;
        if (string.IsNullOrWhiteSpace(opts.Endpoint)) return;

        var handler = new S3DiagnosticHandler(_logger);
        var httpClient = new HttpClient(handler);

        var builder = new MinioClient()
            .WithEndpoint(opts.Endpoint)
            .WithHttpClient(httpClient);

        // Credentials come from garden storage discovery (generated per replica set)
        // or from explicit configuration. Always present after resolution.
        if (!string.IsNullOrWhiteSpace(opts.AccessKey) && !string.IsNullOrWhiteSpace(opts.SecretKey))
        {
            builder = builder.WithCredentials(opts.AccessKey, opts.SecretKey);
        }

        builder = builder.WithSSL(opts.UseSsl);

        builder = builder.WithRegion(opts.Region);

        _client = builder.Build();
    }

    private string ResolveBucket(string container)
    {
        var prefix = _options.Value.BucketPrefix;

        // Lazy resolve: if configurator ran before AppHost.Identity was populated,
        // BucketPrefix may be the default. Re-check at request time.
        if (string.IsNullOrWhiteSpace(prefix))
        {
            var appCode = Koan.Core.Hosting.App.AppHost.Identity.Code;
            if (!string.IsNullOrWhiteSpace(appCode) && appCode != "koan-app")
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
        return await PresignViaMoss(container, key, "GET", expiry, null, ct);
    }

    public async Task<Uri> PresignWrite(string container, string key, TimeSpan expiry, string? contentType = null, CancellationToken ct = default)
    {
        return await PresignViaMoss(container, key, "PUT", expiry, contentType, ct);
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
        if (string.IsNullOrWhiteSpace(mossEndpoint))
        {
            throw new NotSupportedException(
                "Presigned URLs require a Moss HTTP endpoint. Set S3StorageOptions.MossEndpoint or use Zen Garden discovery.");
        }

        var bucket = ResolveBucket(container);
        var url = $"{mossEndpoint.TrimEnd('/')}/api/v1/storage/s3/presign";

        var payload = new
        {
            bucket,
            key,
            method,
            expiry_seconds = (int)expiry.TotalSeconds,
            content_type = contentType
        };

        var response = await _presignHttpClient.PostAsJsonAsync(url, payload, ct);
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

    public void Dispose()
    {
        (_client as IDisposable)?.Dispose();
        _presignHttpClient.Dispose();
    }
}

/// <summary>
/// Diagnostic HTTP handler that logs request/response details for S3 troubleshooting.
/// </summary>
internal sealed class S3DiagnosticHandler : DelegatingHandler
{
    private readonly ILogger? _logger;

    public S3DiagnosticHandler(ILogger? logger) : base(new HttpClientHandler())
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
            var body = await response.Content.ReadAsStringAsync(ct);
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
}
