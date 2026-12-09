using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>
/// An in-process S3 wire-protocol ORACLE on a loopback Kestrel port. It is not a convenience fake: every request is
/// authenticated by an independent Signature Version 4 verifier (header and presigned-query modes, expiry, payload
/// hash), dispatched as the S3 REST operation it is, answered with S3's status codes, headers and XML, and recorded
/// in a <see cref="Journal"/> so a spec can assert what actually crossed the wire. Like the AWS Emulator it is
/// path-style only, starts with no buckets, keeps state in memory, and issues a per-run key pair.
/// </summary>
public sealed partial class S3WireOracle : IAsyncDisposable
{
    private const string LoopbackHost = "127.0.0.1";
    private const string Localhost = "localhost";
    private const string DefaultContentType = "binary/octet-stream";
    private const string CopySourceHeader = "x-amz-copy-source";
    private const string MetadataDirectiveHeader = "x-amz-metadata-directive";
    private const string ContentMd5Header = "Content-MD5";
    private const string ReplaceDirective = "REPLACE";
    private const int MaxPartNumber = 10_000;
    private const long MinimumPartSize = 5L * 1024 * 1024;

    private static readonly HashSet<string> ListParameters = new(StringComparer.Ordinal)
    {
        "list-type", "prefix", "delimiter", "max-keys", "continuation-token", "start-after", "encoding-type", "fetch-owner"
    };

    private readonly WebApplication _app;
    private readonly S3SignatureVerifier _verifier;
    private readonly string? _caDirectory;
    private readonly S3OracleCertificateAuthority? _authority;
    private readonly object _journalGate = new();
    private readonly List<S3JournalEntry> _journal = [];
    private long _sequence;

    private S3WireOracle(
        WebApplication app,
        S3WireOracleOptions options,
        string accessKey,
        string secretKey,
        S3OracleCertificateAuthority? authority,
        string? caDirectory)
    {
        _app = app;
        _authority = authority;
        _caDirectory = caDirectory;
        Region = options.Region;
        MaxKeysPerPage = options.MaxKeysPerPage;
        AccessKey = accessKey;
        SecretKey = secretKey;
        _scheme = authority is null ? Uri.UriSchemeHttp : Uri.UriSchemeHttps;
        CaCertificatePath = caDirectory is null ? null : Path.Combine(caDirectory, "ca.pem");
        _verifier = new S3SignatureVerifier(
            new Dictionary<string, string>(StringComparer.Ordinal) { [accessKey] = secretKey },
            options.Region,
            () => Clock());
    }

    /// <summary>The endpoint, e.g. <c>http://127.0.0.1:54321</c> (or <c>https://</c> when started with HTTPS).</summary>
    public Uri Endpoint { get; private set; } = null!;

    private readonly string _scheme;

    /// <summary>The endpoint without a trailing slash, as an S3 client is configured with it.</summary>
    public string EndpointUrl => Endpoint.GetLeftPart(UriPartial.Authority);

    public int Port { get; private set; }

    public string Region { get; }

    /// <summary>The per-run access key id (<c>ORACLE</c> plus 12 upper-case hex characters).</summary>
    public string AccessKey { get; }

    /// <summary>The per-run secret (40 upper-case hex characters).</summary>
    public string SecretKey { get; }

    /// <summary>When started with HTTPS: the PEM file holding the private root that issued the server certificate.</summary>
    public string? CaCertificatePath { get; }

    /// <summary>The oracle's state, for seeding and for asserting what landed where.</summary>
    public S3OracleStore Store { get; } = new();

    /// <summary>The clock the verifier judges request time and presign expiry by. Specs move it to expire a URL.</summary>
    public Func<DateTimeOffset> Clock { get; set; } = static () => DateTimeOffset.UtcNow;

    /// <summary>The most keys one ListObjectsV2 page carries (see <see cref="S3WireOracleOptions.MaxKeysPerPage"/>).</summary>
    public int MaxKeysPerPage { get; set; }

    /// <summary>
    /// Scripts the wire for a spec. Runs after a request is authenticated and classified, before it is served, with
    /// the operation and bucket; it may hold the request (await a gate) and must be thread-safe, because requests
    /// arrive concurrently. A non-null result answers the request with that status and an S3 <c>InternalError</c>
    /// instead of serving it; null serves it as usual.
    /// </summary>
    public Func<S3Operation, string?, Task<int?>>? Intercept { get; set; }

    /// <summary>Every request so far, in arrival order.</summary>
    public IReadOnlyList<S3JournalEntry> Journal
    {
        get { lock (_journalGate) return _journal.ToArray(); }
    }

    /// <summary>
    /// Every request but the store node's reach probe (an unsigned ListBuckets, sent when the node comes up and on a
    /// recheck): what the store's own operations sent.
    /// </summary>
    public IReadOnlyList<S3JournalEntry> Calls
        => Journal.Where(static entry => !(entry.Operation == S3Operation.ListBuckets && entry.AuthMode == S3AuthMode.Anonymous)).ToArray();

    public IReadOnlyList<S3JournalEntry> JournalOf(S3Operation operation)
        => Journal.Where(entry => entry.Operation == operation).ToArray();

    public void ClearJournal()
    {
        lock (_journalGate) _journal.Clear();
    }

    public static async Task<S3WireOracle> Start(S3WireOracleOptions? options = null)
    {
        options ??= new S3WireOracleOptions();
        S3OracleCertificateAuthority? authority = null;
        string? caDirectory = null;
        if (options.Https)
        {
            authority = S3OracleCertificateAuthority.Create("Koan S3 Oracle");
            caDirectory = Path.Combine(Path.GetTempPath(), "koan-s3-oracle-ca-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(caDirectory);
            authority.WriteRootPem(Path.Combine(caDirectory, "ca.pem"));
        }

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Limits.MaxRequestBodySize = null;
            kestrel.Listen(IPAddress.Loopback, 0, listen =>
            {
                if (authority is not null) listen.UseHttps(authority.ServerCertificate);
            });
        });
        var app = builder.Build();

        var accessKey = "ORACLE" + RandomNumberGenerator.GetHexString(12);
        var secretKey = RandomNumberGenerator.GetHexString(40);
        var oracle = new S3WireOracle(app, options, accessKey, secretKey, authority, caDirectory);
        app.Run(oracle.Handle);
        await app.StartAsync().ConfigureAwait(false);
        // Port 0: the operating system picks the port at the bind, and it is read once the host is listening.
        oracle.Port = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;
        oracle.Endpoint = new Uri($"{oracle._scheme}://{LoopbackHost}:{oracle.Port.ToString(CultureInfo.InvariantCulture)}");
        return oracle;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _app.StopAsync().ConfigureAwait(false);
        }
        finally
        {
            await _app.DisposeAsync().ConfigureAwait(false);
            _authority?.Dispose();
            if (_caDirectory is not null)
            {
                try { Directory.Delete(_caDirectory, recursive: true); }
                catch (IOException) { /* best-effort temp cleanup */ }
                catch (UnauthorizedAccessException) { /* best-effort temp cleanup */ }
            }
        }
    }

    private async Task Handle(HttpContext context)
    {
        var request = context.Request;
        var rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget
                        ?? request.Path.ToUriComponent() + request.QueryString.ToUriComponent();
        var queryIndex = rawTarget.IndexOf('?');
        var rawPath = queryIndex < 0 ? rawTarget : rawTarget[..queryIndex];
        var rawQuery = queryIndex < 0 ? "" : rawTarget[(queryIndex + 1)..];

        byte[] body;
        using (var buffer = new MemoryStream())
        {
            await request.Body.CopyToAsync(buffer, context.RequestAborted).ConfigureAwait(false);
            body = buffer.ToArray();
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers) headers[header.Key] = header.Value.ToString();

        var exchange = new Exchange(context, Interlocked.Increment(ref _sequence), request.Method, rawPath, rawQuery,
            S3SigV4.ParseQuery(rawQuery), headers, body);
        try
        {
            await Process(exchange).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await exchange.Error(500, "InternalError", "The oracle failed: " + ex.Message).ConfigureAwait(false);
        }
        finally
        {
            Record(exchange);
        }
    }

    private async Task Process(Exchange exchange)
    {
        (exchange.Bucket, exchange.Key) = SplitPath(exchange.RawPath);

        if (!IsPathStyleHost(exchange.Header("host")))
        {
            exchange.Operation = S3Operation.VirtualHostRejected;
            exchange.Auth = new S3AuthResult(S3AuthMode.NotEvaluated, S3AuthVerdict.NotEvaluated, 400, "InvalidRequest", null, null);
            await exchange.Error(400, "InvalidRequest", "Virtual-hosted-style requests are not supported; address the bucket in the path.").ConfigureAwait(false);
            return;
        }

        exchange.Operation = Classify(exchange);
        exchange.Auth = _verifier.Verify(new S3SignedRequest(
            exchange.Method,
            exchange.RawPath,
            exchange.Query,
            exchange.Headers,
            S3SigV4.Sha256Hex(exchange.Body)));
        if (!exchange.Auth.Accepted)
        {
            await exchange.Error(exchange.Auth.Status, exchange.Auth.ErrorCode!, exchange.Auth.Message!).ConfigureAwait(false);
            return;
        }

        if (Intercept is { } intercept
            && await intercept(exchange.Operation, exchange.Bucket).ConfigureAwait(false) is { } scripted)
        {
            await exchange.Error(scripted, "InternalError", "The oracle was scripted to fail this request.").ConfigureAwait(false);
            return;
        }

        switch (exchange.Operation)
        {
            case S3Operation.ListBuckets:
                await exchange.Xml(200, S3XmlResponses.ListBuckets(Store.BucketNames())).ConfigureAwait(false);
                break;
            case S3Operation.CreateBucket:
                await CreateBucket(exchange).ConfigureAwait(false);
                break;
            case S3Operation.HeadBucket:
                await HeadBucket(exchange).ConfigureAwait(false);
                break;
            case S3Operation.DeleteBucket:
                await DeleteBucket(exchange).ConfigureAwait(false);
                break;
            case S3Operation.GetBucketLocation:
                if (!Store.BucketExists(exchange.Bucket!)) await NoSuchBucket(exchange).ConfigureAwait(false);
                else await exchange.Xml(200, S3XmlResponses.LocationConstraint(Region)).ConfigureAwait(false);
                break;
            case S3Operation.ListObjectsV2:
                await ListObjectsV2(exchange).ConfigureAwait(false);
                break;
            case S3Operation.PutObject:
                await PutObject(exchange).ConfigureAwait(false);
                break;
            case S3Operation.CopyObject:
                await CopyObject(exchange).ConfigureAwait(false);
                break;
            case S3Operation.InitiateMultipartUpload:
                await InitiateMultipartUpload(exchange).ConfigureAwait(false);
                break;
            case S3Operation.UploadPart:
                await UploadPart(exchange).ConfigureAwait(false);
                break;
            case S3Operation.CompleteMultipartUpload:
                await CompleteMultipartUpload(exchange).ConfigureAwait(false);
                break;
            case S3Operation.AbortMultipartUpload:
                if (!Store.RemoveUpload(exchange.QueryValue("uploadId")!, exchange.Bucket!, exchange.Key!)) await NoSuchUpload(exchange).ConfigureAwait(false);
                else await exchange.Empty(204).ConfigureAwait(false);
                break;
            case S3Operation.GetObject:
            case S3Operation.HeadObject:
                await ReadObject(exchange).ConfigureAwait(false);
                break;
            case S3Operation.DeleteObject:
                // S3 answers 204 whether or not the key existed; only a missing bucket is an error.
                if (!Store.BucketExists(exchange.Bucket!)) await NoSuchBucket(exchange).ConfigureAwait(false);
                else
                {
                    Store.Remove(exchange.Bucket!, exchange.Key!);
                    await exchange.Empty(204).ConfigureAwait(false);
                }

                break;
            default:
                await exchange.Error(501, "NotImplemented", $"The oracle does not implement {exchange.Method} {exchange.RawPath}?{exchange.RawQuery}.").ConfigureAwait(false);
                break;
        }
    }

    private static S3Operation Classify(Exchange exchange)
    {
        var significant = exchange.Query
            .Select(static parameter => parameter.Key)
            .Where(static name => !name.StartsWith("X-Amz-", StringComparison.OrdinalIgnoreCase)
                                  && !name.StartsWith("response-", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);

        bool Only(params string[] allowed) => significant.All(name => allowed.Contains(name, StringComparer.Ordinal));

        if (exchange.Bucket is null)
        {
            return exchange.Method == HttpMethods.Get && significant.Count == 0 ? S3Operation.ListBuckets : S3Operation.Unsupported;
        }

        if (exchange.Key is null)
        {
            return exchange.Method switch
            {
                "PUT" when significant.Count == 0 => S3Operation.CreateBucket,
                "HEAD" when significant.Count == 0 => S3Operation.HeadBucket,
                "DELETE" when significant.Count == 0 => S3Operation.DeleteBucket,
                "GET" when significant.SetEquals(["location"]) => S3Operation.GetBucketLocation,
                "GET" when exchange.QueryValue("list-type") == "2" && significant.All(ListParameters.Contains) => S3Operation.ListObjectsV2,
                "GET" when !significant.Contains("list-type") && significant.All(ListParameters.Contains) => S3Operation.ListObjectsV1,
                _ => S3Operation.Unsupported,
            };
        }

        var copy = exchange.Header(CopySourceHeader) is not null;
        return exchange.Method switch
        {
            "PUT" when significant.SetEquals(["partNumber", "uploadId"]) && !copy => S3Operation.UploadPart,
            "PUT" when significant.Count == 0 && copy => S3Operation.CopyObject,
            "PUT" when significant.Count == 0 => S3Operation.PutObject,
            "POST" when significant.SetEquals(["uploads"]) => S3Operation.InitiateMultipartUpload,
            "POST" when significant.SetEquals(["uploadId"]) => S3Operation.CompleteMultipartUpload,
            "DELETE" when significant.SetEquals(["uploadId"]) => S3Operation.AbortMultipartUpload,
            "DELETE" when Only("versionId") => S3Operation.DeleteObject,
            "GET" when Only("versionId") => S3Operation.GetObject,
            "HEAD" when Only("versionId") => S3Operation.HeadObject,
            _ => S3Operation.Unsupported,
        };
    }

    private async Task CreateBucket(Exchange exchange)
    {
        var bucket = exchange.Bucket!;
        if (!IsValidBucketName(bucket))
        {
            await exchange.Error(400, "InvalidBucketName", "The specified bucket is not valid.", ("BucketName", bucket)).ConfigureAwait(false);
            return;
        }

        if (!Store.CreateBucket(bucket) && !string.Equals(Region, "us-east-1", StringComparison.Ordinal))
        {
            // Amazon S3 answers 409 everywhere except us-east-1, where re-creating an owned bucket is a legacy 200.
            await exchange.Error(409, "BucketAlreadyOwnedByYou",
                "Your previous request to create the named bucket succeeded and you already own it.", ("BucketName", bucket)).ConfigureAwait(false);
            return;
        }

        exchange.Context.Response.Headers["Location"] = "/" + bucket;
        await exchange.Empty(200).ConfigureAwait(false);
    }

    private async Task HeadBucket(Exchange exchange)
    {
        if (!Store.BucketExists(exchange.Bucket!))
        {
            await exchange.Empty(404).ConfigureAwait(false);
            exchange.ErrorCode = "NoSuchBucket";
            return;
        }

        exchange.Context.Response.Headers["x-amz-bucket-region"] = Region;
        await exchange.Empty(200).ConfigureAwait(false);
    }

    private async Task DeleteBucket(Exchange exchange)
    {
        switch (Store.DeleteBucket(exchange.Bucket!))
        {
            case null:
                await NoSuchBucket(exchange).ConfigureAwait(false);
                break;
            case false:
                await exchange.Error(409, "BucketNotEmpty", "The bucket you tried to delete is not empty.", ("BucketName", exchange.Bucket)).ConfigureAwait(false);
                break;
            default:
                await exchange.Empty(204).ConfigureAwait(false);
                break;
        }
    }

    private async Task ListObjectsV2(Exchange exchange)
    {
        var bucket = exchange.Bucket!;
        if (!Store.BucketExists(bucket))
        {
            await NoSuchBucket(exchange).ConfigureAwait(false);
            return;
        }

        var prefix = exchange.QueryValue("prefix") ?? "";
        var delimiter = exchange.QueryValue("delimiter") is { Length: > 0 } declared ? declared : null;
        var startAfter = exchange.QueryValue("start-after");
        var continuation = exchange.QueryValue("continuation-token");
        var encoding = exchange.QueryValue("encoding-type");
        if (encoding is not null && !string.Equals(encoding, "url", StringComparison.Ordinal))
        {
            await exchange.Error(400, "InvalidArgument", "Invalid Encoding Method specified in Request").ConfigureAwait(false);
            return;
        }

        var maxKeys = 1000;
        if (exchange.QueryValue("max-keys") is { } maxText
            && (!int.TryParse(maxText, NumberStyles.None, CultureInfo.InvariantCulture, out maxKeys)))
        {
            await exchange.Error(400, "InvalidArgument", "Provided max-keys not an integer or within integer range").ConfigureAwait(false);
            return;
        }

        (string Value, bool IsPrefix)? marker = null;
        if (continuation is not null)
        {
            marker = DecodeToken(continuation);
            if (marker is null)
            {
                await exchange.Error(400, "InvalidArgument", "The continuation token provided is incorrect").ConfigureAwait(false);
                return;
            }
        }

        // One ordered stream of entries: keys, with keys under a delimiter rolled up into common prefixes.
        var entries = new List<(string Value, bool IsPrefix, S3StoredObject? Stored)>();
        foreach (var (key, stored) in Store.Snapshot(bucket))
        {
            if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            if (startAfter is not null && string.CompareOrdinal(key, startAfter) <= 0) continue;
            if (delimiter is not null)
            {
                var cut = key.IndexOf(delimiter, prefix.Length, StringComparison.Ordinal);
                if (cut >= 0)
                {
                    var common = key[..(cut + delimiter.Length)];
                    if (entries.Count == 0 || entries[^1].Value != common) entries.Add((common, true, null));
                    continue;
                }
            }

            entries.Add((key, false, stored));
        }

        if (marker is { } resume)
        {
            entries = entries
                .Where(entry => string.CompareOrdinal(entry.Value, resume.Value) > 0
                                && !(resume.IsPrefix && entry.Value.StartsWith(resume.Value, StringComparison.Ordinal)))
                .ToList();
        }

        var pageSize = Math.Max(0, Math.Min(maxKeys, MaxKeysPerPage));
        var page = entries.Take(pageSize).ToList();
        string? next = entries.Count > page.Count && page.Count > 0 ? EncodeToken(page[^1].Value, page[^1].IsPrefix) : null;

        await exchange.Xml(200, S3XmlResponses.ListObjectsV2(
            bucket,
            prefix,
            delimiter,
            maxKeys,
            continuation,
            next,
            startAfter,
            encoding is not null,
            page.Where(static entry => !entry.IsPrefix).Select(static entry => new KeyValuePair<string, S3StoredObject>(entry.Value, entry.Stored!)).ToList(),
            page.Where(static entry => entry.IsPrefix).Select(static entry => entry.Value).ToList())).ConfigureAwait(false);
    }

    private async Task PutObject(Exchange exchange)
    {
        if (!await DigestMatches(exchange).ConfigureAwait(false)) return;
        var stored = new S3StoredObject(exchange.Body, exchange.Header("content-type") ?? DefaultContentType, Md5Hex(exchange.Body), Now(),
            exchange.Header("x-amz-meta-koan-name"));
        if (!Store.Put(exchange.Bucket!, exchange.Key!, stored))
        {
            await NoSuchBucket(exchange).ConfigureAwait(false);
            return;
        }

        exchange.Context.Response.Headers.ETag = stored.QuotedETag;
        await exchange.Empty(200).ConfigureAwait(false);
    }

    private async Task CopyObject(Exchange exchange)
    {
        exchange.CopySource = exchange.Header(CopySourceHeader);
        var source = Uri.UnescapeDataString(exchange.CopySource!).TrimStart('/');
        var version = source.IndexOf("?versionId=", StringComparison.Ordinal);
        if (version >= 0) source = source[..version];
        var slash = source.IndexOf('/');
        if (slash <= 0 || slash == source.Length - 1)
        {
            await exchange.Error(400, "InvalidArgument", "Copy Source must mention the source bucket and key: sourcebucket/sourcekey").ConfigureAwait(false);
            return;
        }

        var sourceBucket = source[..slash];
        var sourceKey = source[(slash + 1)..];
        if (!Store.BucketExists(sourceBucket))
        {
            await exchange.Error(404, "NoSuchBucket", "The specified bucket does not exist", ("BucketName", sourceBucket)).ConfigureAwait(false);
            return;
        }

        if (!Store.TryGet(sourceBucket, sourceKey, out var original))
        {
            await exchange.Error(404, "NoSuchKey", "The specified key does not exist.", ("Key", sourceKey)).ConfigureAwait(false);
            return;
        }

        var replace = string.Equals(exchange.Header(MetadataDirectiveHeader), ReplaceDirective, StringComparison.OrdinalIgnoreCase);
        if (!replace && sourceBucket == exchange.Bucket && sourceKey == exchange.Key)
        {
            await exchange.Error(400, "InvalidRequest",
                "This copy request is illegal because it is trying to copy an object to itself without changing the object's metadata.").ConfigureAwait(false);
            return;
        }

        var copy = new S3StoredObject(
            original.Data,
            replace ? exchange.Header("content-type") ?? DefaultContentType : original.ContentType,
            original.ETag,
            Now(),
            original.GivenName);
        if (!Store.Put(exchange.Bucket!, exchange.Key!, copy))
        {
            await NoSuchBucket(exchange).ConfigureAwait(false);
            return;
        }

        await exchange.Xml(200, S3XmlResponses.CopyObject(copy.QuotedETag, copy.LastModified)).ConfigureAwait(false);
    }

    private async Task InitiateMultipartUpload(Exchange exchange)
    {
        if (!Store.BucketExists(exchange.Bucket!))
        {
            await NoSuchBucket(exchange).ConfigureAwait(false);
            return;
        }

        var uploadId = Store.InitiateUpload(exchange.Bucket!, exchange.Key!, exchange.Header("content-type") ?? DefaultContentType);
        await exchange.Xml(200, S3XmlResponses.InitiateMultipartUpload(exchange.Bucket!, exchange.Key!, uploadId)).ConfigureAwait(false);
    }

    private async Task UploadPart(Exchange exchange)
    {
        if (!int.TryParse(exchange.QueryValue("partNumber"), NumberStyles.None, CultureInfo.InvariantCulture, out var partNumber)
            || partNumber is < 1 or > MaxPartNumber)
        {
            await exchange.Error(400, "InvalidArgument", "Part number must be an integer between 1 and 10000, inclusive").ConfigureAwait(false);
            return;
        }

        if (!Store.BucketExists(exchange.Bucket!))
        {
            await NoSuchBucket(exchange).ConfigureAwait(false);
            return;
        }

        if (!await DigestMatches(exchange).ConfigureAwait(false)) return;
        var etag = Md5Hex(exchange.Body);
        if (!Store.TryStorePart(exchange.QueryValue("uploadId")!, exchange.Bucket!, exchange.Key!, partNumber, exchange.Body, etag))
        {
            await NoSuchUpload(exchange).ConfigureAwait(false);
            return;
        }

        exchange.Context.Response.Headers.ETag = "\"" + etag + "\"";
        await exchange.Empty(200).ConfigureAwait(false);
    }

    private async Task CompleteMultipartUpload(Exchange exchange)
    {
        var uploadId = exchange.QueryValue("uploadId")!;
        var requested = S3XmlResponses.ParseCompleteMultipartUpload(exchange.Body);
        if (requested is null || requested.Count == 0)
        {
            await exchange.Error(400, "MalformedXML", "The XML you provided was not well-formed or did not validate against our published schema.").ConfigureAwait(false);
            return;
        }

        for (var index = 1; index < requested.Count; index++)
        {
            if (requested[index].PartNumber <= requested[index - 1].PartNumber)
            {
                await exchange.Error(400, "InvalidPartOrder", "The list of parts was not in ascending order.").ConfigureAwait(false);
                return;
            }
        }

        var upload = Store.PeekUpload(uploadId, exchange.Bucket!, exchange.Key!);
        if (upload is null)
        {
            await NoSuchUpload(exchange).ConfigureAwait(false);
            return;
        }

        using var assembled = new MemoryStream();
        using var etagHash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        for (var index = 0; index < requested.Count; index++)
        {
            var (number, etag) = requested[index];
            if (!upload.Value.Parts.TryGetValue(number, out var part) || !string.Equals(part.ETag, etag, StringComparison.OrdinalIgnoreCase))
            {
                await exchange.Error(400, "InvalidPart", "One or more of the specified parts could not be found.").ConfigureAwait(false);
                return;
            }

            if (index < requested.Count - 1 && part.Data.LongLength < MinimumPartSize)
            {
                await exchange.Error(400, "EntityTooSmall", "Your proposed upload is smaller than the minimum allowed object size.").ConfigureAwait(false);
                return;
            }

            assembled.Write(part.Data);
            etagHash.AppendData(Convert.FromHexString(part.ETag));
        }

        var multipartETag = Convert.ToHexStringLower(etagHash.GetHashAndReset()) + "-" + requested.Count.ToString(CultureInfo.InvariantCulture);
        var stored = new S3StoredObject(assembled.ToArray(), upload.Value.ContentType, multipartETag, Now());
        if (!Store.Put(exchange.Bucket!, exchange.Key!, stored))
        {
            await NoSuchBucket(exchange).ConfigureAwait(false);
            return;
        }

        Store.RemoveUpload(uploadId, exchange.Bucket!, exchange.Key!);
        await exchange.Xml(200, S3XmlResponses.CompleteMultipartUpload(
            $"{EndpointUrl}/{exchange.Bucket}/{exchange.Key}", exchange.Bucket!, exchange.Key!, stored.QuotedETag)).ConfigureAwait(false);
    }

    private async Task ReadObject(Exchange exchange)
    {
        var head = exchange.Operation == S3Operation.HeadObject;
        exchange.Range = exchange.Header("range");
        if (!Store.BucketExists(exchange.Bucket!))
        {
            await NoSuchBucket(exchange).ConfigureAwait(false);
            return;
        }

        if (!Store.TryGet(exchange.Bucket!, exchange.Key!, out var stored))
        {
            await exchange.Error(404, "NoSuchKey", "The specified key does not exist.", ("Key", exchange.Key)).ConfigureAwait(false);
            return;
        }

        var response = exchange.Context.Response;
        var length = stored.Data.LongLength;
        var outcome = S3ByteRange.Resolve(exchange.Range, length, out var range);
        if (outcome == S3ByteRange.Outcome.Unsatisfiable)
        {
            response.Headers.ContentRange = "bytes */" + length.ToString(CultureInfo.InvariantCulture);
            await exchange.Error(416, "InvalidRange", "The requested range is not satisfiable",
                ("RangeRequested", exchange.Range), ("ActualObjectSize", length.ToString(CultureInfo.InvariantCulture))).ConfigureAwait(false);
            return;
        }

        response.Headers.ETag = stored.QuotedETag;
        response.Headers.LastModified = stored.LastModified.ToString("R", CultureInfo.InvariantCulture);
        response.Headers.AcceptRanges = "bytes";
        response.ContentType = stored.ContentType;

        var partial = outcome == S3ByteRange.Outcome.Partial;
        var offset = partial ? range.First : 0;
        var count = partial ? range.Length : length;
        exchange.Status = partial ? 206 : 200;
        response.StatusCode = exchange.Status;
        response.ContentLength = count;

        // A satisfiable Range answers 206 with Content-Range on HEAD as well as GET. That is what the AWS Emulator
        // was measured to do, and it is the answer Minio 7.0.0's ranged GetObject cannot survive; the oracle keeps
        // AWS's behavior rather than the client's preference, so a provider that leans on the SDK's ranged read
        // fails here too (STOR-0013).
        if (partial) response.Headers.ContentRange = range.ContentRange(length);
        if (head) return;
        await response.Body.WriteAsync(stored.Data.AsMemory((int)offset, (int)count), exchange.Context.RequestAborted).ConfigureAwait(false);
    }

    private async Task<bool> DigestMatches(Exchange exchange)
    {
        var declared = exchange.Header(ContentMd5Header);
        if (declared is null) return true;
        byte[] expected;
        try
        {
            expected = Convert.FromBase64String(declared);
        }
        catch (FormatException)
        {
            await exchange.Error(400, "InvalidDigest", "The Content-MD5 you specified was invalid.").ConfigureAwait(false);
            return false;
        }

        if (CryptographicOperations.FixedTimeEquals(expected, MD5.HashData(exchange.Body))) return true;
        await exchange.Error(400, "BadDigest", "The Content-MD5 you specified did not match what we received.").ConfigureAwait(false);
        return false;
    }

    private static Task NoSuchBucket(Exchange exchange)
        => exchange.Error(404, "NoSuchBucket", "The specified bucket does not exist", ("BucketName", exchange.Bucket));

    private static Task NoSuchUpload(Exchange exchange)
        => exchange.Error(404, "NoSuchUpload",
            "The specified multipart upload does not exist. The upload ID might be invalid, or the multipart upload might have been aborted or completed.",
            ("UploadId", exchange.QueryValue("uploadId")));

    private DateTimeOffset Now() => DateTimeOffset.FromUnixTimeSeconds(Clock().ToUnixTimeSeconds());

    private static string Md5Hex(byte[] data) => Convert.ToHexStringLower(MD5.HashData(data));

    private static string EncodeToken(string value, bool isPrefix)
        => Convert.ToHexString(Encoding.UTF8.GetBytes((isPrefix ? "p" : "k") + value));

    private static (string Value, bool IsPrefix)? DecodeToken(string token)
    {
        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromHexString(token));
            return text.Length == 0 || text[0] is not ('p' or 'k') ? null : (text[1..], text[0] == 'p');
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static (string? Bucket, string? Key) SplitPath(string rawPath)
    {
        var trimmed = rawPath.TrimStart('/');
        if (trimmed.Length == 0) return (null, null);
        var slash = trimmed.IndexOf('/');
        if (slash < 0) return (Uri.UnescapeDataString(trimmed), null);
        var bucket = Uri.UnescapeDataString(trimmed[..slash]);
        var rawKey = trimmed[(slash + 1)..];
        return (bucket, rawKey.Length == 0 ? null : Uri.UnescapeDataString(rawKey));
    }

    private static bool IsPathStyleHost(string? host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        var name = host;
        if (name.StartsWith('['))
        {
            var close = name.IndexOf(']');
            name = close > 0 ? name[1..close] : name;
        }
        else
        {
            var colon = name.LastIndexOf(':');
            if (colon > 0) name = name[..colon];
        }

        return IPAddress.TryParse(name, out _) || string.Equals(name, Localhost, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsValidBucketName(string bucket)
        => BucketNamePattern().IsMatch(bucket) && !bucket.Contains("..", StringComparison.Ordinal) && !IPAddress.TryParse(bucket, out _);

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]$", RegexOptions.CultureInvariant)]
    private static partial Regex BucketNamePattern();

    private void Record(Exchange exchange)
    {
        var auth = exchange.Auth;
        var entry = new S3JournalEntry(
            exchange.Sequence,
            exchange.Method,
            exchange.RawPath,
            exchange.RawQuery,
            exchange.Bucket,
            exchange.Key,
            exchange.Operation,
            auth?.Mode ?? S3AuthMode.NotEvaluated,
            auth?.Verdict ?? S3AuthVerdict.NotEvaluated,
            exchange.Status,
            exchange.ErrorCode,
            exchange.Range ?? exchange.Header("range"),
            exchange.CopySource ?? exchange.Header(CopySourceHeader),
            exchange.Header(S3SignatureVerifier.AmzContentSha256),
            exchange.Body.LongLength);
        lock (_journalGate) _journal.Add(entry);
    }


    /// <summary>One request/response in flight, carrying what the journal records about it.</summary>
    private sealed class Exchange(
        HttpContext context,
        long sequence,
        string method,
        string rawPath,
        string rawQuery,
        IReadOnlyList<KeyValuePair<string, string>> query,
        IReadOnlyDictionary<string, string> headers,
        byte[] body)
    {
        public HttpContext Context { get; } = context;
        public long Sequence { get; } = sequence;
        public string Method { get; } = method;
        public string RawPath { get; } = rawPath;
        public string RawQuery { get; } = rawQuery;
        public IReadOnlyList<KeyValuePair<string, string>> Query { get; } = query;
        public IReadOnlyDictionary<string, string> Headers { get; } = headers;
        public byte[] Body { get; } = body;
        public string? Bucket { get; set; }
        public string? Key { get; set; }
        public S3Operation Operation { get; set; }
        public S3AuthResult? Auth { get; set; }
        public int Status { get; set; }
        public string? ErrorCode { get; set; }
        public string? Range { get; set; }
        public string? CopySource { get; set; }

        public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;

        public string? QueryValue(string name)
        {
            foreach (var (key, value) in Query)
            {
                if (string.Equals(key, name, StringComparison.Ordinal)) return value;
            }

            return null;
        }

        public Task Empty(int status)
        {
            Status = status;
            Context.Response.StatusCode = status;
            // 204 carries no Content-Length at all (RFC 9110 §8.6); everything else says "no body" explicitly.
            if (status != 204) Context.Response.ContentLength = 0;
            return Task.CompletedTask;
        }

        public async Task Xml(int status, byte[] document)
        {
            Status = status;
            Context.Response.StatusCode = status;
            Context.Response.ContentType = S3XmlResponses.ContentType;
            Context.Response.ContentLength = document.Length;
            await Context.Response.Body.WriteAsync(document, Context.RequestAborted).ConfigureAwait(false);
        }

        /// <summary>An S3 error: XML body for every method but HEAD, which S3 answers with the status alone.</summary>
        public Task Error(int status, string code, string message, params (string Name, string? Value)[] details)
        {
            ErrorCode = code;
            if (string.Equals(Method, HttpMethods.Head, StringComparison.Ordinal))
            {
                return Empty(status);
            }

            var resource = Bucket is null ? "/" : Key is null ? "/" + Bucket : "/" + Bucket + "/" + Key;
            var all = details.Append(("Resource", resource));
            if (Bucket is not null && details.All(static detail => detail.Name != "BucketName")) all = all.Append(("BucketName", Bucket));
            return Xml(status, S3XmlResponses.Error(code, message, Sequence.ToString("X16", CultureInfo.InvariantCulture), all));
        }
    }
}
