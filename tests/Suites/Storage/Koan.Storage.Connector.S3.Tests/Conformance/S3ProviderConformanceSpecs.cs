using System.Net;
using System.Text;
using Koan.Storage.Abstractions;
using Koan.Storage.Connector.S3;

namespace Koan.Storage.Connector.S3.Tests.Conformance;

/// <summary>
/// The S3 provider's own contract (buckets, the bucket prefix, presigning, directory markers, refused credentials;
/// everything a store owes is in <c>Koan.Storage.TestKit</c>), written once and held against two backends: the in-process wire oracle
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
    protected const string Ghost = "ghost";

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

    protected virtual void ThenBucketWasNeverCreated(string bucket) { }

    protected virtual void ThenBucketWasCreatedOnce(string bucket) { }

    protected virtual void ThenPresignedRequestsWereRefused(string bucket, string key, bool expired) { }

    protected virtual void ThenWrongCredentialsWereRefusedBySignature(bool wrongAccessKey) { }

    // ---- listing ----

    [Fact]
    public async Task ListObjects_skips_directory_markers()
    {
        var provider = Provider();
        await provider.Write(Docs, "set/item.bin", new MemoryStream([1]), "application/octet-stream");
        // A console's folder marker: a key the layer's grammar refuses, written past it as an outside tool would.
        await provider.Write(provider.Names.Container(Docs), new ObjectKey("set/marker/"), new MemoryStream([]), "application/x-directory");

        (await ListKeys(provider, Docs, "set/")).Should().Equal("set/item.bin");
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

        (await provider.Head(Docs, "inbox/forged.txt")).Should().BeNull();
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
        await ((Func<Task>)(() => intruder.Head(Docs, "guarded.txt"))).Should().ThrowAsync<Exception>("an authorization failure is not 'not there'");
        await ((Func<Task>)(() => intruder.Delete(Docs, "guarded.txt"))).Should().ThrowAsync<Exception>();
        var read = await ((Func<Task>)(() => intruder.OpenRead(Docs, "guarded.txt"))).Should().ThrowAsync<Exception>();
        read.Which.Should().NotBeOfType<FileNotFoundException>();
        var list = async () =>
        {
            await foreach (var _ in intruder.ListObjects(Docs, null)) { }
        };
        await list.Should().ThrowAsync<Exception>();

        (await Provider().Head(Docs, "guarded.txt")).Should().NotBeNull("the refused delete must not have removed anything");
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
