using System.Net;
using System.Security.Cryptography;
using System.Text;
using Koan.Storage.Abstractions;
using Koan.Storage.Connector.S3;

namespace Koan.Storage.Connector.S3.Tests.Conformance;

/// <summary>
/// The S3 provider's behavioral contract, written once and held against two backends: the in-process wire oracle
/// (<c>Koan.Storage.Connector.S3.Tests</c>, every ratchet) and the real AWS Emulator
/// (<c>Koan.Storage.Connector.S3.AwsEmulator.Tests</c>, container lane), so both are judged by identical assertions.
/// Every spec writes into buckets named for its own fresh prefix (<c>&lt;prefix&gt;-&lt;container&gt;</c>).
/// <para>
/// The <c>Then*</c> hooks are where a backend that can see the wire adds evidence of HOW the behavior happened (the
/// oracle's request journal); a backend that cannot see it (the emulator) leaves them empty. The behavioral
/// assertions themselves never depend on a hook.
/// </para>
/// </summary>
public abstract class S3ProviderConformanceSpecs : IAsyncLifetime
{
    protected const string Docs = "docs";
    protected const string Copies = "copies";
    protected const string Ghost = "ghost";
    protected const string RangePayload = "0123456789abcdefghij";
    protected const long MiB = 1024 * 1024;

    private readonly List<S3StorageProvider> _providers = [];

    protected S3ProviderConformanceSpecs()
    {
        Prefix = "kt" + Guid.NewGuid().ToString("N")[..10];
    }

    /// <summary>This spec's bucket prefix; no other spec ever writes under it.</summary>
    protected string Prefix { get; }

    protected string Bucket(string container) => $"{Prefix}-{container}";

    /// <summary>A fresh options instance pointing at the backend (endpoint, keys, region, private root).</summary>
    protected abstract S3StorageOptions BackendOptions();

    /// <summary>A plain HTTP client, no SDK, able to reach the backend (trusting its private root when it has one).</summary>
    protected abstract HttpClient CreateBareHttpClient();

    /// <summary>Makes a presigned URL minted with <paramref name="expiry"/> stale for the backend.</summary>
    protected abstract Task MoveClockPast(TimeSpan expiry);

    /// <summary>Requests the backend has received so far, or null when it cannot count them.</summary>
    protected virtual int? WireRequestCount => null;

    public virtual ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public virtual ValueTask DisposeAsync()
    {
        foreach (var provider in _providers) provider.Dispose();
        _providers.Clear();
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    /// <summary>A provider on the backend under this spec's prefix, auto-creating buckets, never discovering.</summary>
    protected S3StorageProvider Provider(Action<S3StorageOptions>? configure = null)
    {
        var options = BackendOptions();
        options.BucketPrefix = Prefix;
        options.AutoCreateBuckets = true;
        options.DiscoverEmulator = false;
        configure?.Invoke(options);
        var provider = new S3StorageProvider(Microsoft.Extensions.Options.Options.Create(options));
        _providers.Add(provider);
        return provider;
    }

    // ---- hooks (wire evidence where the backend can show it) ----

    protected virtual void ThenUploadsWereSignedAndStored(string bucket, string key, byte[] expected) { }

    protected virtual void ThenRangeWasServedPartially(string bucket, string key, long first, long last) { }

    protected virtual void ThenListingFollowedContinuation(string bucket, string prefix) { }

    protected virtual void ThenCopyWasOneServerSideRequest(string sourceBucket, string sourceKey, string targetBucket, string targetKey) { }

    protected virtual void ThenBucketWasNeverCreated(string bucket) { }

    protected virtual void ThenBucketWasCreatedOnce(string bucket) { }

    protected virtual void ThenPresignedRequestsWereRefused(string bucket, string key, bool expired) { }

    protected virtual void ThenWrongCredentialsWereRefusedBySignature(bool wrongAccessKey) { }

    // ---- round trips ----

    [Fact]
    public async Task Write_then_OpenRead_round_trips_bytes()
    {
        var provider = Provider();
        var payload = Encoding.UTF8.GetBytes("hello from koan " + Prefix);

        await provider.Write(Docs, "greeting.txt", new MemoryStream(payload), "text/plain");

        (await ReadAll(await provider.OpenRead(Docs, "greeting.txt"))).Should().Equal(payload);
        ThenUploadsWereSignedAndStored(Bucket(Docs), "greeting.txt", payload);
    }

    [Fact]
    public async Task A_multi_megabyte_stream_of_unknown_length_round_trips()
    {
        var provider = Provider();
        var payload = new byte[(20 * MiB) + 123];
        new Random(20261128).NextBytes(payload);

        await provider.Write(Docs, "big/unknown-length.bin", new NonSeekableStream(new MemoryStream(payload)), "application/octet-stream");

        var stat = await provider.Head(Docs, "big/unknown-length.bin");
        stat.Should().NotBeNull();
        stat!.Length.Should().Be(payload.LongLength);
        var read = await ReadAll(await provider.OpenRead(Docs, "big/unknown-length.bin"));
        read.LongLength.Should().Be(payload.LongLength);
        SHA256.HashData(read).Should().Equal(SHA256.HashData(payload));
        ThenUploadsWereSignedAndStored(Bucket(Docs), "big/unknown-length.bin", payload);
    }

    [Fact]
    public async Task Keys_with_spaces_and_non_ascii_round_trip_and_list_under_their_own_name()
    {
        var provider = Provider();
        const string key = "folder/with space/naïve résumé.txt";
        var payload = Encoding.UTF8.GetBytes("unicode key");

        await provider.Write(Docs, key, new MemoryStream(payload), "text/plain");

        (await ReadAll(await provider.OpenRead(Docs, key))).Should().Equal(payload);
        (await ListKeys(provider, Docs, "folder/")).Should().Equal(key);
    }

    [Fact]
    public async Task Head_reports_length_content_type_md5_etag_and_last_modified()
    {
        var provider = Provider();
        var payload = Encoding.UTF8.GetBytes("{\"invoice\":42}");

        await provider.Write(Docs, "invoice.json", new MemoryStream(payload), "application/json");
        var stat = await provider.Head(Docs, "invoice.json");

        stat.Should().NotBeNull();
        stat!.Length.Should().Be(payload.Length);
        stat.ContentType.Should().Be("application/json");
        // A single-part, unencrypted S3 object's entity tag is the MD5 of its bytes.
        stat.ETag!.Trim('"').Should().Be(Convert.ToHexStringLower(MD5.HashData(payload)));
        stat.LastModified.Should().NotBeNull();
        stat.LastModified!.Value.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(10));
    }

    [Fact]
    public async Task Head_reports_a_missing_object_and_a_missing_bucket_as_absence()
    {
        var provider = Provider();
        await provider.Write(Docs, "present.txt", new MemoryStream([1]), "text/plain");

        (await provider.Head(Docs, "absent.txt")).Should().BeNull();
        (await provider.Head(Ghost, "absent.txt")).Should().BeNull();
    }

    // ---- ranges ----

    [Theory]
    [InlineData(0L, 0L, "0")]
    [InlineData(5L, 9L, "56789")]
    [InlineData(19L, 19L, "j")]
    [InlineData(15L, 1000L, "fghij")]
    [InlineData(10L, null, "abcdefghij")]
    [InlineData(null, 4L, "01234")]
    public async Task OpenReadRange_is_inclusive_and_clamps_to_the_last_byte(long? from, long? to, string expected)
    {
        var provider = Provider();
        await provider.Write(Docs, "range.txt", new MemoryStream(Encoding.ASCII.GetBytes(RangePayload)), "text/plain");

        var (stream, length) = await provider.OpenReadRange(Docs, "range.txt", from, to);

        length.Should().Be(expected.Length);
        Encoding.ASCII.GetString(await ReadAll(stream)).Should().Be(expected);
        var first = from ?? 0;
        ThenRangeWasServedPartially(Bucket(Docs), "range.txt", first, first + expected.Length - 1);
    }

    [Theory]
    [InlineData(20L, null)]
    [InlineData(25L, 30L)]
    [InlineData(5L, 2L)]
    public async Task OpenReadRange_refuses_an_unsatisfiable_range(long? from, long? to)
    {
        var provider = Provider();
        await provider.Write(Docs, "range.txt", new MemoryStream(Encoding.ASCII.GetBytes(RangePayload)), "text/plain");

        var act = () => provider.OpenReadRange(Docs, "range.txt", from, to);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    public async Task OpenReadRange_of_a_zero_length_object_is_empty(long? from)
    {
        var provider = Provider();
        await provider.Write(Docs, "empty.bin", new MemoryStream([]), "application/octet-stream");

        var (stream, length) = await provider.OpenReadRange(Docs, "empty.bin", from, null);

        length.Should().Be(0);
        (await ReadAll(stream)).Should().BeEmpty();
    }

    [Fact]
    public async Task Reads_of_a_missing_object_or_bucket_throw_FileNotFound()
    {
        var provider = Provider();
        await provider.Write(Docs, "present.txt", new MemoryStream([1]), "text/plain");

        await ((Func<Task>)(() => provider.OpenRead(Docs, "absent.txt"))).Should().ThrowAsync<FileNotFoundException>();
        await ((Func<Task>)(() => provider.OpenRead(Ghost, "absent.txt"))).Should().ThrowAsync<FileNotFoundException>();
        await ((Func<Task>)(() => provider.OpenReadRange(Docs, "absent.txt", 0, 1))).Should().ThrowAsync<FileNotFoundException>();
        await ((Func<Task>)(() => provider.OpenReadRange(Ghost, "absent.txt", 0, 1))).Should().ThrowAsync<FileNotFoundException>();
    }

    // ---- listing ----

    [Fact]
    public async Task ListObjects_returns_exactly_the_prefix_across_pages_and_skips_directory_markers()
    {
        var provider = Provider();
        var expected = new Dictionary<string, long>(StringComparer.Ordinal);
        for (var index = 0; index < 7; index++)
        {
            var key = $"set/item-{index}.bin";
            var payload = new byte[index + 1];
            await provider.Write(Docs, key, new MemoryStream(payload), "application/octet-stream");
            expected[key] = payload.Length;
        }

        await provider.Write(Docs, "other/x.bin", new MemoryStream([9]), "application/octet-stream");
        await provider.Write(Docs, "other/y.bin", new MemoryStream([9, 9]), "application/octet-stream");
        await provider.Write(Docs, "set/marker/", new MemoryStream([]), "application/x-directory");

        var listed = new List<StorageObjectInfo>();
        await foreach (var item in provider.ListObjects(Docs, "set/")) listed.Add(item);

        listed.Select(static item => item.Key).Should().BeEquivalentTo(expected.Keys);
        listed.Should().OnlyContain(item => item.Size == expected[item.Key] && !string.IsNullOrEmpty(item.ETag));
        listed.Should().OnlyContain(item => (item.LastModified - DateTimeOffset.UtcNow).Duration() < TimeSpan.FromMinutes(10));
        (await ListKeys(provider, Docs, null)).Should().HaveCount(9);
        ThenListingFollowedContinuation(Bucket(Docs), "set/");
    }

    [Fact]
    public async Task ListObjects_of_an_empty_prefix_is_empty()
    {
        var provider = Provider();
        await provider.Write(Docs, "a.txt", new MemoryStream([1]), "text/plain");

        (await ListKeys(provider, Docs, "nothing-here/")).Should().BeEmpty();
    }

    // ---- delete / exists ----

    [Fact]
    public async Task Delete_reports_whether_an_object_was_removed()
    {
        var provider = Provider();
        await provider.Write(Docs, "doomed.txt", new MemoryStream([1, 2, 3]), "text/plain");

        (await provider.Delete(Docs, "doomed.txt")).Should().BeTrue();
        (await provider.Exists(Docs, "doomed.txt")).Should().BeFalse();
        (await provider.Delete(Docs, "doomed.txt")).Should().BeFalse("S3 answers 204 for an absent key, so absence has to be asked");
        (await provider.Delete(Ghost, "doomed.txt")).Should().BeFalse();
    }

    [Fact]
    public async Task Exists_distinguishes_present_missing_object_and_missing_bucket()
    {
        var provider = Provider();
        await provider.Write(Docs, "here.txt", new MemoryStream([1]), "text/plain");

        (await provider.Exists(Docs, "here.txt")).Should().BeTrue();
        (await provider.Exists(Docs, "not-here.txt")).Should().BeFalse();
        (await provider.Exists(Ghost, "not-here.txt")).Should().BeFalse();
    }

    // ---- copy ----

    [Fact]
    public async Task Copy_is_server_side_preserves_content_type_and_reports_a_missing_source()
    {
        var provider = Provider();
        var payload = Encoding.UTF8.GetBytes("# copied markdown");
        await provider.Write(Docs, "orig.md", new MemoryStream(payload), "text/markdown");
        await provider.Write(Copies, "seed.txt", new MemoryStream([0]), "text/plain");

        (await provider.Copy(Docs, "orig.md", Copies, "dup.md")).Should().BeTrue();
        (await provider.Copy(Docs, "orig.md", Docs, "dup-same-bucket.md")).Should().BeTrue();

        (await ReadAll(await provider.OpenRead(Copies, "dup.md"))).Should().Equal(payload);
        (await ReadAll(await provider.OpenRead(Docs, "dup-same-bucket.md"))).Should().Equal(payload);
        (await provider.Head(Copies, "dup.md"))!.ContentType.Should().Be("text/markdown");
        (await provider.Copy(Docs, "no-such-source.md", Copies, "never.md")).Should().BeFalse();
        (await provider.Exists(Copies, "never.md")).Should().BeFalse();
        ThenCopyWasOneServerSideRequest(Bucket(Docs), "orig.md", Bucket(Copies), "dup.md");
    }

    // ---- buckets ----

    [Fact]
    public async Task With_AutoCreateBuckets_off_a_missing_bucket_surfaces_and_is_not_created()
    {
        var strict = Provider(options => options.AutoCreateBuckets = false);

        var act = () => strict.Write("strict", "a.txt", new MemoryStream([1]), "text/plain");

        await act.Should().ThrowAsync<Exception>();
        ThenBucketWasNeverCreated(Bucket("strict"));

        // Behavioral proof on every backend, wire-visible or not: had the failed attempt created the bucket, the
        // same strict provider's second attempt would now succeed. It must fail exactly as the first did.
        await act.Should().ThrowAsync<Exception>("a failed strict write must not have created the bucket");

        // Off means "do not create", not "cannot write": once the bucket exists the same provider writes. That this
        // same instance then succeeds also rules out TLS trust, keys or connectivity as the cause of the failures above.
        await Provider().Write("strict", "seed.txt", new MemoryStream([1]), "text/plain");
        await strict.Write("strict", "a.txt", new MemoryStream([7]), "text/plain");
        (await ReadAll(await strict.OpenRead("strict", "a.txt"))).Should().Equal([7]);
    }

    [Fact]
    public async Task With_AutoCreateBuckets_on_a_missing_bucket_is_created_once()
    {
        var provider = Provider();

        await provider.Write("fresh", "one.txt", new MemoryStream([1]), "text/plain");
        await provider.Write("fresh", "two.txt", new MemoryStream([2]), "text/plain");

        (await ListKeys(provider, "fresh", null)).Should().BeEquivalentTo(["one.txt", "two.txt"]);
        ThenBucketWasCreatedOnce(Bucket("fresh"));
    }

    [Fact]
    public async Task BucketPrefix_maps_a_container_to_prefix_dash_container()
    {
        var writer = Provider();
        await writer.Write("alpha-docs", "mapped.txt", new MemoryStream([4, 2]), "text/plain");

        // The same physical bucket reached through a different (prefix, container) split proves the mapping is
        // exactly "<BucketPrefix>-<container>".
        var reader = Provider(options => options.BucketPrefix = Prefix + "-alpha");
        (await ReadAll(await reader.OpenRead("docs", "mapped.txt"))).Should().Equal([4, 2]);
    }

    // ---- presign ----

    [Fact]
    public async Task PresignRead_mints_a_SigV4_URL_a_bare_HttpClient_can_use_and_tampering_breaks()
    {
        var provider = Provider();
        var payload = Encoding.UTF8.GetBytes("presigned read " + Prefix);
        await provider.Write(Docs, "shared/report.txt", new MemoryStream(payload), "text/plain");
        var before = WireRequestCount;

        var url = await provider.PresignRead(Docs, "shared/report.txt", TimeSpan.FromMinutes(5));

        if (before is not null) WireRequestCount.Should().Be(before, "a presigned URL is signed locally, with no network call");
        AssertPresignShape(url, Bucket(Docs), "shared/report.txt", expiresSeconds: 300);
        using var http = CreateBareHttpClient();
        using (var response = await http.GetAsync(url))
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await response.Content.ReadAsByteArrayAsync()).Should().Equal(payload);
        }

        using (var tampered = await http.GetAsync(Tamper(url)))
        {
            tampered.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await tampered.Content.ReadAsStringAsync()).Should().Contain("SignatureDoesNotMatch");
        }

        ThenPresignedRequestsWereRefused(Bucket(Docs), "shared/report.txt", expired: false);
    }

    [Fact]
    public async Task PresignWrite_mints_a_URL_a_bare_HttpClient_can_PUT_to_and_tampering_breaks()
    {
        var provider = Provider();
        await provider.Write(Docs, "seed.txt", new MemoryStream([0]), "text/plain");
        var payload = Encoding.UTF8.GetBytes("uploaded by a browser " + Prefix);
        var before = WireRequestCount;

        var url = await provider.PresignWrite(Docs, "inbox/upload.txt", TimeSpan.FromMinutes(10), "text/plain");
        var forged = await provider.PresignWrite(Docs, "inbox/forged.txt", TimeSpan.FromMinutes(10), "text/plain");

        if (before is not null) WireRequestCount.Should().Be(before, "a presigned URL is signed locally, with no network call");
        AssertPresignShape(url, Bucket(Docs), "inbox/upload.txt", expiresSeconds: 600);
        using var http = CreateBareHttpClient();
        using (var put = await http.PutAsync(url, Content(payload, "text/plain")))
        {
            put.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await ReadAll(await provider.OpenRead(Docs, "inbox/upload.txt"))).Should().Equal(payload);

        using (var tampered = await http.PutAsync(Tamper(forged), Content(payload, "text/plain")))
        {
            tampered.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        (await provider.Exists(Docs, "inbox/forged.txt")).Should().BeFalse();
        ThenPresignedRequestsWereRefused(Bucket(Docs), "inbox/forged.txt", expired: false);
    }

    [Fact]
    public async Task An_expired_presigned_URL_is_refused()
    {
        var provider = Provider();
        await provider.Write(Docs, "short-lived.txt", new MemoryStream([5]), "text/plain");
        var url = await provider.PresignRead(Docs, "short-lived.txt", TimeSpan.FromSeconds(1));

        await MoveClockPast(TimeSpan.FromSeconds(1));

        using var http = CreateBareHttpClient();
        using var response = await http.GetAsync(url);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        ThenPresignedRequestsWereRefused(Bucket(Docs), "short-lived.txt", expired: true);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(604_801)]
    public async Task A_presign_expiry_outside_one_second_to_seven_days_is_refused_before_a_URL_exists(int seconds)
    {
        var provider = Provider();
        var before = WireRequestCount;

        var read = () => provider.PresignRead(Docs, "x.txt", TimeSpan.FromSeconds(seconds));
        var write = () => provider.PresignWrite(Docs, "x.txt", TimeSpan.FromSeconds(seconds));

        await read.Should().ThrowAsync<ArgumentException>();
        await write.Should().ThrowAsync<ArgumentException>();
        if (before is not null) WireRequestCount.Should().Be(before);
    }

    [Fact]
    public async Task A_seven_day_presign_is_the_longest_allowed()
    {
        var provider = Provider();

        var url = await provider.PresignRead(Docs, "week.txt", TimeSpan.FromDays(7));

        AssertPresignShape(url, Bucket(Docs), "week.txt", expiresSeconds: 604_800);
    }

    // ---- failure is not absence ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wrong_credentials_surface_as_failures_and_are_never_reported_as_absence(bool wrongAccessKey)
    {
        await Provider().Write(Docs, "guarded.txt", new MemoryStream([1]), "text/plain");
        var intruder = Provider(options =>
        {
            if (wrongAccessKey) options.AccessKey = "AKIAKOANUNKNOWN00000";
            else options.SecretKey = new string('0', 40);
        });

        await ((Func<Task>)(() => intruder.Write(Docs, "intrusion.txt", new MemoryStream([1]), "text/plain"))).Should().ThrowAsync<Exception>();
        await ((Func<Task>)(() => intruder.Exists(Docs, "guarded.txt"))).Should().ThrowAsync<Exception>("an authorization failure is not 'not there'");
        await ((Func<Task>)(() => intruder.Head(Docs, "guarded.txt"))).Should().ThrowAsync<Exception>();
        await ((Func<Task>)(() => intruder.Delete(Docs, "guarded.txt"))).Should().ThrowAsync<Exception>();
        var read = await ((Func<Task>)(() => intruder.OpenRead(Docs, "guarded.txt"))).Should().ThrowAsync<Exception>();
        read.Which.Should().NotBeOfType<FileNotFoundException>();
        var list = async () =>
        {
            await foreach (var _ in intruder.ListObjects(Docs, null)) { }
        };
        await list.Should().ThrowAsync<Exception>();

        (await Provider().Exists(Docs, "guarded.txt")).Should().BeTrue("the refused delete must not have removed anything");
        ThenWrongCredentialsWereRefusedBySignature(wrongAccessKey);
    }

    // ---- helpers ----

    protected static Task<byte[]> ReadAll(Stream stream) => S3ProviderTestIo.ReadAll(stream);

    protected static async Task<List<string>> ListKeys(S3StorageProvider provider, string container, string? prefix)
    {
        var keys = new List<string>();
        await foreach (var item in provider.ListObjects(container, prefix)) keys.Add(item.Key);
        return keys;
    }

    protected void AssertPresignShape(Uri url, string bucket, string key, int expiresSeconds)
    {
        var endpoint = new Uri(BackendOptions().Endpoint!);
        url.Host.Should().Be(endpoint.Host, "S3 addressing is path-style: the bucket never moves into the host");
        url.Port.Should().Be(endpoint.Port);
        Uri.UnescapeDataString(url.AbsolutePath).Should().Be($"/{bucket}/{key}");
        var query = ParseQuery(url.Query);
        query.Should().ContainKey("X-Amz-Algorithm").WhoseValue.Should().Be("AWS4-HMAC-SHA256");
        query.Should().ContainKey("X-Amz-Credential").WhoseValue.Should().EndWith("/s3/aws4_request");
        query.Should().ContainKey("X-Amz-Date");
        query.Should().ContainKey("X-Amz-SignedHeaders").WhoseValue.Should().Contain("host");
        query.Should().ContainKey("X-Amz-Signature").WhoseValue.Should().MatchRegex("^[0-9a-f]{64}$");
        query.Should().ContainKey("X-Amz-Expires").WhoseValue.Should().Be(expiresSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Flips the last hex digit of <c>X-Amz-Signature</c>, leaving everything else byte-identical.</summary>
    protected static Uri Tamper(Uri url)
    {
        var text = url.AbsoluteUri;
        var marker = text.IndexOf("X-Amz-Signature=", StringComparison.Ordinal);
        marker.Should().BeGreaterThan(0);
        var end = text.IndexOf('&', marker);
        var last = (end < 0 ? text.Length : end) - 1;
        var flipped = text[last] == '0' ? '1' : '0';
        return new Uri(text[..last] + flipped + text[(last + 1)..]);
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0) continue;
            values[Uri.UnescapeDataString(part[..separator])] = Uri.UnescapeDataString(part[(separator + 1)..]);
        }

        return values;
    }

    private static ByteArrayContent Content(byte[] payload, string contentType)
    {
        var content = new ByteArrayContent(payload);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        return content;
    }
}
