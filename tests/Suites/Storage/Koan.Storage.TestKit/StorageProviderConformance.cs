using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Storage.Abstractions;
using Koan.Storage.Infrastructure;
using Koan.Storage.Keys;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Storage.TestKit;

/// <summary>
/// The storage layer's conformance class (ARCH-0151, storage layer 9). A store's test project derives it once and
/// supplies one fixture: the provider name a profile elects, and how to point that store at its backend. Every spec
/// then drives the store through <see cref="IStorageService"/> on a real <c>AddKoan()</c> host, so what it proves is
/// what an application sees: one profile, <see cref="Profile"/>, elects the store, and each spec works in containers
/// no other spec uses.
/// </summary>
/// <remarks>
/// Every operation runs as an explicit host operation (<see cref="StorageScope.HostScoped"/>), so a host whose
/// references activate segmentation (tenancy) still reaches the store under the logical key. The <c>Then*</c> hooks
/// are where a fixture that can see the wire adds evidence of how a behaviour happened; the assertions here never
/// depend on one.
/// </remarks>
public abstract class StorageProviderConformance : IAsyncLifetime
{
    /// <summary>The profile the kit configures; it elects <see cref="Store"/>.</summary>
    public const string Profile = "kit";

    /// <summary>A second profile over the same store with its native ranged read hidden, so the layer's fallback runs.</summary>
    public const string NoRangesProfile = "kit-noranges";

    protected const string Docs = "docs";
    protected const string Copies = "copies";
    protected const string Ghost = "ghost";
    protected const string RangePayload = "0123456789abcdefghij";
    protected const long MiB = 1024 * 1024;

    private IntegrationHost? _host;

    /// <summary>A stamp no other spec uses; a fixture isolates the backend by it (a bucket prefix, a directory).</summary>
    protected string Prefix { get; } = "kt" + Guid.NewGuid().ToString("N")[..10];

    /// <summary>The provider name the profile elects.</summary>
    protected abstract string Store { get; }

    /// <summary>Points the store at its backend, under <see cref="Prefix"/>. The kit adds the profile and calls
    /// <c>AddKoan()</c>.</summary>
    protected abstract void Configure(KoanIntegrationHost.Builder host);

    /// <summary>The service the specs drive.</summary>
    protected IStorageService Storage
        => (_host ?? throw new InvalidOperationException("The host has not started.")).Services
            .GetRequiredService<IStorageService>();

    public virtual async ValueTask InitializeAsync()
    {
        var profiles = $"{StorageConstants.Constants.Configuration.Section}:{StorageConstants.Constants.Configuration.Keys.Profiles}";
        var builder = KoanIntegrationHost.Configure()
            .WithSetting($"{StorageConstants.Constants.Configuration.Section}:{StorageConstants.Constants.Configuration.Keys.DefaultProfile}", Profile)
            .WithSetting($"{profiles}:{Profile}:Provider", Store)
            .WithSetting($"{profiles}:{Profile}:Container", Docs)
            .WithSetting($"{profiles}:{NoRangesProfile}:Provider", RangesHidden.StoreName)
            .WithSetting($"{profiles}:{NoRangesProfile}:Container", Docs);
        Configure(builder);
        var store = Store;
        _host = await builder
            .ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddSingleton<IBlobStore>(provider => new RangesHidden(provider, store));
            })
            .Start();
    }

    public virtual async ValueTask DisposeAsync()
    {
        if (_host is not null) await _host.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    // ---- hooks (wire evidence where the backend can show it) ----

    protected virtual void ThenWriteWasStored(string container, string key, byte[] expected) { }

    protected virtual void ThenETagDescribes(byte[] payload, string etag) { }

    protected virtual void ThenRangeWasServedPartially(string container, string key, long first, long last) { }

    protected virtual void ThenListingFollowedContinuation(string container, string prefix) { }

    protected virtual void ThenCopyWasOneServerSideRequest(string sourceContainer, string targetContainer, string key) { }

    // ---- round trips ----

    [Fact]
    public async Task Write_then_Read_round_trips_bytes()
    {
        var payload = Encoding.UTF8.GetBytes("hello from koan " + Prefix);

        await Put(Docs, "greeting.txt", new MemoryStream(payload), "text/plain");

        (await ReadAll(Docs, "greeting.txt")).Should().Equal(payload);
        ThenWriteWasStored(Docs, "greeting.txt", payload);
    }

    [Fact]
    public async Task A_multi_megabyte_stream_of_unknown_length_round_trips()
    {
        var payload = new byte[(20 * MiB) + 123];
        new Random(20261128).NextBytes(payload);

        await Put(Docs, "big/unknown-length.bin", new NonSeekableStream(new MemoryStream(payload)), "application/octet-stream");

        var stat = await Head(Docs, "big/unknown-length.bin");
        stat.Should().NotBeNull();
        stat!.Length.Should().Be(payload.LongLength);
        var read = await ReadAll(Docs, "big/unknown-length.bin");
        read.LongLength.Should().Be(payload.LongLength);
        SHA256.HashData(read).Should().Equal(SHA256.HashData(payload));
        ThenWriteWasStored(Docs, "big/unknown-length.bin", payload);
    }

    [Fact]
    public async Task Keys_with_spaces_and_non_ascii_round_trip_and_list_under_their_own_name()
    {
        const string key = "folder/with space/naïve résumé.txt";
        var payload = Encoding.UTF8.GetBytes("unicode key");

        await Put(Docs, key, new MemoryStream(payload), "text/plain");

        (await ReadAll(Docs, key)).Should().Equal(payload);
        (await ListKeys(Docs, "folder/")).Should().Equal(key);
    }

    [Fact]
    public async Task Head_reports_length_content_type_etag_and_last_modified()
    {
        var payload = Encoding.UTF8.GetBytes("{\"invoice\":42}");

        await Put(Docs, "invoice.json", new MemoryStream(payload), "application/json");
        var stat = await Head(Docs, "invoice.json");

        stat.Should().NotBeNull();
        stat!.Length.Should().Be(payload.Length);
        stat.ContentType.Should().Be("application/json");
        stat.ETag.Should().NotBeNullOrEmpty();
        ThenETagDescribes(payload, stat.ETag!);
        stat.LastModified.Should().NotBeNull();
        stat.LastModified!.Value.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(10));
    }

    [Fact]
    public async Task Head_reports_a_missing_object_and_a_missing_container_as_absence()
    {
        await Put(Docs, "present.txt", new MemoryStream([1]), "text/plain");

        (await Head(Docs, "absent.txt")).Should().BeNull();
        (await Head(Ghost, "absent.txt")).Should().BeNull();
    }

    // ---- ranges ----

    [Theory]
    [InlineData(0L, 0L, "0")]
    [InlineData(5L, 9L, "56789")]
    [InlineData(19L, 19L, "j")]
    [InlineData(15L, 1000L, "fghij")]
    [InlineData(10L, null, "abcdefghij")]
    [InlineData(null, 4L, "01234")]
    public async Task ReadRange_is_inclusive_and_clamps_to_the_last_byte(long? from, long? to, string expected)
    {
        await Put(Docs, "range.txt", new MemoryStream(Encoding.ASCII.GetBytes(RangePayload)), "text/plain");

        var (stream, length) = await ReadRange(Docs, "range.txt", from, to);

        length.Should().Be(expected.Length);
        Encoding.ASCII.GetString(await Drain(stream)).Should().Be(expected);
        var first = from ?? 0;
        ThenRangeWasServedPartially(Docs, "range.txt", first, first + expected.Length - 1);
    }

    [Theory]
    [InlineData(0L, 0L, "0")]
    [InlineData(5L, 9L, "56789")]
    [InlineData(15L, 1000L, "fghij")]
    [InlineData(10L, null, "abcdefghij")]
    [InlineData(null, 4L, "01234")]
    public async Task RangeMeaning_without_a_native_ranged_read_the_layer_slices_the_same_bytes(long? from, long? to, string expected)
    {
        await Put(Docs, "range.txt", new MemoryStream(Encoding.ASCII.GetBytes(RangePayload)), "text/plain");

        var (stream, length) = await ReadRange(Docs, "range.txt", from, to, NoRangesProfile);

        length.Should().Be(expected.Length);
        Encoding.ASCII.GetString(await Drain(stream)).Should().Be(expected);
    }

    [Fact]
    public async Task RangeMeaning_without_a_native_ranged_read_means_the_same()
    {
        await Put(Docs, "range.txt", new MemoryStream(Encoding.ASCII.GetBytes(RangePayload)), "text/plain");
        await Put(Docs, "empty.bin", new MemoryStream([]), "application/octet-stream");

        var past = await ((Func<Task>)(() => ReadRange(Docs, "range.txt", 20, null, NoRangesProfile))).Should().ThrowAsync<AdapterFailureException>();
        past.Which.Meaning.FamilyKind.Should().Be(StorageFailureKind.RangeNotSatisfiable);
        var (empty, length) = await ReadRange(Docs, "empty.bin", 3, null, NoRangesProfile);
        length.Should().Be(0);
        (await Drain(empty)).Should().BeEmpty();
        await ThenNotFound(() => ReadRange(Docs, "absent.txt", 0, 1, NoRangesProfile));
    }

    [Theory]
    [InlineData(20L, null)]
    [InlineData(25L, 30L)]
    public async Task RangeMeaning_a_range_past_the_end_is_not_satisfiable(long? from, long? to)
    {
        await Put(Docs, "range.txt", new MemoryStream(Encoding.ASCII.GetBytes(RangePayload)), "text/plain");

        var act = () => ReadRange(Docs, "range.txt", from, to);

        var failure = await act.Should().ThrowAsync<AdapterFailureException>();
        failure.Which.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        failure.Which.Meaning.FamilyKind.Should().Be(StorageFailureKind.RangeNotSatisfiable);
    }

    [Theory]
    [InlineData(5L, 2L)]
    [InlineData(-1L, null)]
    public async Task RangeMeaning_a_range_that_is_not_a_range_is_refused_before_the_store_is_asked(long? from, long? to)
    {
        await Put(Docs, "range.txt", new MemoryStream(Encoding.ASCII.GetBytes(RangePayload)), "text/plain");

        var act = () => ReadRange(Docs, "range.txt", from, to);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(7L)]
    public async Task RangeMeaning_any_range_of_a_zero_length_object_is_empty(long? from)
    {
        await Put(Docs, "empty.bin", new MemoryStream([]), "application/octet-stream");

        var (stream, length) = await ReadRange(Docs, "empty.bin", from, null);

        length.Should().Be(0);
        (await Drain(stream)).Should().BeEmpty();
    }

    [Fact]
    public async Task NotFoundMeaning_reads_of_a_missing_object_or_container_fail_with_NotFound()
    {
        await Put(Docs, "present.txt", new MemoryStream([1]), "text/plain");

        await ThenNotFound(() => Read(Docs, "absent.txt"));
        await ThenNotFound(() => Read(Ghost, "absent.txt"));
        await ThenNotFound(() => ReadRange(Docs, "absent.txt", 0, 1));
        await ThenNotFound(() => ReadRange(Ghost, "absent.txt", 0, 1));
    }

    // ---- names ----

    [Theory]
    [InlineData("")]
    [InlineData("/leading.txt")]
    [InlineData("trailing/")]
    [InlineData("a//b.txt")]
    [InlineData("a/./b.txt")]
    [InlineData("a/../b.txt")]
    [InlineData("..")]
    [InlineData("bell\u0007.txt")]
    public async Task KeyGrammar_a_key_outside_the_shared_grammar_is_refused_before_any_store_sees_it(string key)
    {
        await ((Func<Task>)(() => Put(Docs, key, new MemoryStream([1]), "text/plain"))).Should().ThrowAsync<ArgumentException>();
        await ((Func<Task>)(() => Read(Docs, key))).Should().ThrowAsync<ArgumentException>();
        await ((Func<Task>)(() => Head(Docs, key))).Should().ThrowAsync<ArgumentException>();
        await ((Func<Task>)(() => Delete(Docs, key))).Should().ThrowAsync<ArgumentException>();
        (await ListKeys(Docs, null)).Should().BeEmpty("nothing reached the store");
    }

    // ---- listing ----

    [Fact]
    public async Task ListObjects_returns_exactly_the_prefix_across_pages()
    {
        var expected = new Dictionary<string, long>(StringComparer.Ordinal);
        for (var index = 0; index < 7; index++)
        {
            var key = $"set/item-{index}.bin";
            var payload = new byte[index + 1];
            await Put(Docs, key, new MemoryStream(payload), "application/octet-stream");
            expected[key] = payload.Length;
        }

        await Put(Docs, "other/x.bin", new MemoryStream([9]), "application/octet-stream");
        await Put(Docs, "other/y.bin", new MemoryStream([9, 9]), "application/octet-stream");

        var listed = await List(Docs, "set/");

        listed.Select(static item => item.Key).Should().BeEquivalentTo(expected.Keys);
        listed.Should().OnlyContain(item => item.Size == expected[item.Key] && !string.IsNullOrEmpty(item.ETag));
        listed.Should().OnlyContain(item => (item.LastModified - DateTimeOffset.UtcNow).Duration() < TimeSpan.FromMinutes(10));
        (await ListKeys(Docs, null)).Should().HaveCount(9);
        ThenListingFollowedContinuation(Docs, "set/");
    }

    [Fact]
    public async Task ListPrefix_is_ordinal_and_case_sensitive()
    {
        await Put(Docs, "Case/upper.txt", new MemoryStream([1]), "text/plain");
        await Put(Docs, "case/lower.txt", new MemoryStream([2]), "text/plain");

        (await ListKeys(Docs, "case/")).Should().Equal("case/lower.txt");
        (await ListKeys(Docs, "Case/")).Should().Equal("Case/upper.txt");
    }

    [Fact]
    public async Task ListObjects_of_an_empty_prefix_is_empty()
    {
        await Put(Docs, "a.txt", new MemoryStream([1]), "text/plain");

        (await ListKeys(Docs, "nothing-here/")).Should().BeEmpty();
    }

    // ---- delete / exists ----

    [Fact]
    public async Task Delete_reports_whether_an_object_was_removed()
    {
        await Put(Docs, "doomed.txt", new MemoryStream([1, 2, 3]), "text/plain");

        (await Delete(Docs, "doomed.txt")).Should().BeTrue();
        (await Exists(Docs, "doomed.txt")).Should().BeFalse();
        (await Delete(Docs, "doomed.txt")).Should().BeFalse("absence is reported, not assumed");
        (await Delete(Ghost, "doomed.txt")).Should().BeFalse();
    }

    [Fact]
    public async Task Exists_distinguishes_present_missing_object_and_missing_container()
    {
        await Put(Docs, "here.txt", new MemoryStream([1]), "text/plain");

        (await Exists(Docs, "here.txt")).Should().BeTrue();
        (await Exists(Docs, "not-here.txt")).Should().BeFalse();
        (await Exists(Ghost, "not-here.txt")).Should().BeFalse();
    }

    // ---- transfer ----

    [Fact]
    public async Task Transfer_within_a_store_copies_bytes_and_content_type_and_refuses_a_missing_source()
    {
        var payload = Encoding.UTF8.GetBytes("# copied markdown");
        await Put(Docs, "orig.md", new MemoryStream(payload), "text/markdown");
        await Put(Copies, "seed.txt", new MemoryStream([0]), "text/plain");

        await Transfer(Docs, "orig.md", Copies);

        (await ReadAll(Copies, "orig.md")).Should().Equal(payload);
        (await Head(Copies, "orig.md"))!.ContentType.Should().Be("text/markdown");
        (await Exists(Docs, "orig.md")).Should().BeTrue("a transfer without deleteSource keeps the source");
        await ThenNotFound(() => Transfer(Docs, "no-such-source.md", Copies));
        (await Exists(Copies, "no-such-source.md")).Should().BeFalse();
        ThenCopyWasOneServerSideRequest(Docs, Copies, "orig.md");
    }

    private static async Task ThenNotFound(Func<Task> act)
    {
        var failure = await act.Should().ThrowAsync<AdapterFailureException>();
        failure.Which.Kind.Should().Be(AdapterFailureKind.NotFound);
    }

    // ---- operations, each an explicit host operation ----

    protected async Task<StorageObject> Put(string container, string key, Stream content, string? contentType)
    {
        using (StorageScope.HostScoped()) return await Storage.Put(Profile, container, key, content, contentType);
    }

    protected async Task<Stream> Read(string container, string key)
    {
        using (StorageScope.HostScoped()) return await Storage.Read(Profile, container, key);
    }

    protected async Task<(Stream Stream, long? Length)> ReadRange(string container, string key, long? from, long? to, string profile = Profile)
    {
        using (StorageScope.HostScoped()) return await Storage.ReadRange(profile, container, key, from, to);
    }

    protected async Task<ObjectStat?> Head(string container, string key)
    {
        using (StorageScope.HostScoped()) return await Storage.Head(Profile, container, key);
    }

    protected async Task<bool> Exists(string container, string key)
    {
        using (StorageScope.HostScoped()) return await Storage.Exists(Profile, container, key);
    }

    protected async Task<bool> Delete(string container, string key)
    {
        using (StorageScope.HostScoped()) return await Storage.Delete(Profile, container, key);
    }

    protected async Task<StorageObject> Transfer(string container, string key, string targetContainer)
    {
        using (StorageScope.HostScoped()) return await Storage.TransferToProfile(Profile, container, key, Profile, targetContainer);
    }

    protected async Task<List<StorageObjectInfo>> List(string container, string? prefix)
    {
        var listed = new List<StorageObjectInfo>();
        IAsyncEnumerable<StorageObjectInfo> source;
        using (StorageScope.HostScoped()) source = Storage.ListObjects(Profile, container, prefix);
        await foreach (var item in source) listed.Add(item);
        return listed;
    }

    protected async Task<List<string>> ListKeys(string container, string? prefix)
        => (await List(container, prefix)).Select(static item => item.Key).ToList();

    protected async Task<byte[]> ReadAll(string container, string key) => await Drain(await Read(container, key));

    /// <summary>Drains and disposes <paramref name="stream"/>, returning every byte it produced.</summary>
    protected static async Task<byte[]> Drain(Stream stream)
    {
        await using (stream)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            return buffer.ToArray();
        }
    }

    /// <summary>The elected store with every capability but its own members hidden, as a store without them would be.</summary>
    private sealed class RangesHidden(IServiceProvider services, string inner) : IBlobStore
    {
        public const string StoreName = "kit-ranges-hidden";
        private IBlobStore? _inner;

        private IBlobStore Inner => _inner ??= services.GetServices<IBlobStore>().First(store => store.Name == inner);

        public string Name => StoreName;
        public StorageProviderPlacement Placement => StorageProviderPlacement.Remote;
        public StorageNames Names => Inner.Names;
        public Koan.Core.Failures.FailureMap Failures => Inner.Failures;

        public Task Write(ContainerName container, ObjectKey key, Stream content, string? contentType, CancellationToken ct = default)
            => Inner.Write(container, key, content, contentType, ct);

        public Task<Stream> OpenRead(ContainerName container, ObjectKey key, CancellationToken ct = default)
            => Inner.OpenRead(container, key, ct);

        public Task<ObjectStat?> Head(ContainerName container, ObjectKey key, CancellationToken ct = default)
            => Inner.Head(container, key, ct);

        public Task<bool> Delete(ContainerName container, ObjectKey key, CancellationToken ct = default)
            => Inner.Delete(container, key, ct);
    }
}
