using AwesomeAssertions;
using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;
using Koan.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Koan.Cache.AdapterSurface.TestKit;

/// <summary>
/// Provider-neutral Cache contract. Concrete family cells own composition and infrastructure and
/// return one started lifetime; this base proves only behavior shared by every Cache store.
/// </summary>
/// <remarks>
/// The host runs on a controlled clock that the cell registers before <c>AddKoan()</c>: the layer judges every
/// record on it, so the expiry mandates below hold on any store without waiting. A store never reads a clock.
/// Each host starts under an application code the kit chooses; the layer names every record <c>{code}/k/{key}</c>
/// (cache layer 5, T4), so the kit reads the store by the name the layer issued.
/// <para>The kit derives the core conformance class (register R4) on the pillar's <c>cache</c> node, under which each
/// store's node sits: <c>ProbeContract</c>, <c>SecretRedaction</c> and <c>HostClock</c> run on every cache store. A
/// cache store has no probe of its own (Redis stands on the shared <c>redis</c> node, which its own suite proves), so
/// the secret check is the one that bites: the store's credential appears in no log, fact, health sample or node.</para>
/// </remarks>
public abstract class CacheAdapterConformanceSpecs : AdapterConformance, IAsyncLifetime
{
    private static readonly DateTimeOffset Epoch = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private IAsyncDisposable? _lifetime;
    private ICacheClient? _client;
    private ICacheStore? _store;
    private readonly string _application = Application("conformance");

    protected abstract string Provider { get; }

    /// <summary>The pillar's node; each store's node is under it.</summary>
    protected sealed override string Node => "cache";

    /// <summary>The controlled clock; the cell registers it as the host's <see cref="TimeProvider"/>.</summary>
    protected FakeTimeProvider Clock { get; } = new(Epoch);

    /// <summary>Starts one host whose <c>Koan:Application:Code</c> is <paramref name="application"/>. A second call
    /// in one test starts another application on the same store.</summary>
    protected abstract Task<(IServiceProvider Services, IAsyncDisposable Lifetime)> StartHost(
        string application, CancellationToken cancellationToken);

    public async ValueTask InitializeAsync()
    {
        var started = await StartHost(_application, TestContext.Current.CancellationToken).ConfigureAwait(false);
        _lifetime = started.Lifetime;
        _client = started.Services.GetRequiredService<ICacheClient>();
        _store = StoreOf(started.Services);
        _store.Should().NotBeNull(
            $"Cache provider '{Provider}' must activate through the concrete cell's normal composition path");
        started.Services.GetRequiredService<TimeProvider>().Should().BeSameAs(Clock,
            "the cell registers the kit's clock before AddKoan()");

        var probe = Key("elected");
        await _client.CreateEntry<string>(probe).WithAbsoluteTtl(TimeSpan.FromMinutes(5))
            .Set("probe", TestContext.Current.CancellationToken).ConfigureAwait(false);
        (await _store!.Read(Name(_application, probe), TestContext.Current.CancellationToken).ConfigureAwait(false)).Should().NotBeNull(
            $"the cell must elect '{Provider}' as a tier, so a write through the client reaches it");
    }

    public virtual async ValueTask DisposeAsync()
    {
        if (_lifetime is not null) await _lifetime.DisposeAsync().ConfigureAwait(false);
    }

    [Fact]
    public async Task Set_then_get_returns_the_value()
    {
        var entry = Client.CreateEntry<string>(Key("set-get")).WithAbsoluteTtl(TimeSpan.FromMinutes(5));
        await entry.Set("hello", Ct);
        (await entry.Get(Ct)).Should().Be("hello");
    }

    [Fact]
    public async Task Get_on_missing_key_returns_default()
    {
        (await Client.CreateEntry<string>(Key("missing")).Get(Ct)).Should().BeNull();
    }

    [Fact]
    public async Task Exists_tracks_set_and_remove()
    {
        var entry = Client.CreateEntry<string>(Key("exists")).WithAbsoluteTtl(TimeSpan.FromMinutes(5));
        (await entry.Exists(Ct)).Should().BeFalse();
        await entry.Set("value", Ct);
        (await entry.Exists(Ct)).Should().BeTrue();
        await entry.Remove(Ct);
        (await entry.Exists(Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task Set_overwrites_the_previous_value()
    {
        var entry = Client.CreateEntry<string>(Key("overwrite")).WithAbsoluteTtl(TimeSpan.FromMinutes(5));
        await entry.Set("first", Ct);
        await entry.Set("second", Ct);
        (await entry.Get(Ct)).Should().Be("second");
    }

    [Fact]
    public async Task Different_keys_remain_independent()
    {
        var first = Client.CreateEntry<string>(Key("first")).WithAbsoluteTtl(TimeSpan.FromMinutes(5));
        var second = Client.CreateEntry<string>(Key("second")).WithAbsoluteTtl(TimeSpan.FromMinutes(5));
        await first.Set("alpha", Ct);
        await second.Set("bravo", Ct);
        await first.Remove(Ct);
        (await second.Get(Ct)).Should().Be("bravo");
    }

    [Fact]
    public async Task Remove_on_missing_key_is_idempotent()
    {
        var entry = Client.CreateEntry<string>(Key("remove-missing"));
        await entry.Remove(Ct);
        (await entry.Exists(Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task Strongly_typed_complex_values_round_trip()
    {
        var entry = Client.CreateEntry<SamplePayload>(Key("complex")).WithAbsoluteTtl(TimeSpan.FromMinutes(5));
        await entry.Set(new SamplePayload(42, "Hitchhiker", ["alpha", "beta"]), Ct);
        var value = await entry.Get(Ct);
        value.Should().NotBeNull();
        value!.Id.Should().Be(42);
        value.Name.Should().Be("Hitchhiker");
        value.Tags.Should().Equal("alpha", "beta");
    }

    [Fact]
    public async Task Expiry_means_the_entry_is_gone_at_its_absolute_ttl_on_the_host_clock()
    {
        var entry = Client.CreateEntry<string>(Key("expiry")).WithAbsoluteTtl(TimeSpan.FromSeconds(5));
        await entry.Set("value", Ct);

        Clock.Advance(TimeSpan.FromSeconds(4));
        (await entry.Get(Ct)).Should().Be("value");
        Clock.Advance(TimeSpan.FromSeconds(2));
        (await entry.Get(Ct)).Should().BeNull();
        (await entry.Exists(Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task Sliding_means_each_fresh_read_moves_the_entry_and_the_absolute_ttl_bounds_it()
    {
        var entry = Client.CreateEntry<string>(Key("sliding"))
            .WithAbsoluteTtl(TimeSpan.FromSeconds(30))
            .WithSlidingTtl(TimeSpan.FromSeconds(10));
        await entry.Set("value", Ct);

        for (var read = 0; read < 3; read++)
        {
            Clock.Advance(TimeSpan.FromSeconds(8));
            (await entry.Get(Ct)).Should().Be("value", "a fresh read within the window moves it");
        }

        Clock.Advance(TimeSpan.FromSeconds(7));
        (await entry.Get(Ct)).Should().BeNull("sliding never carries an entry past its absolute ttl");
    }

    [Fact]
    public async Task A_reader_that_allows_staleness_gets_the_entry_past_its_ttl_within_the_window_and_not_after()
    {
        var entry = Client.CreateEntry<string>(Key("stale"))
            .WithAbsoluteTtl(TimeSpan.FromSeconds(5))
            .AllowStaleFor(TimeSpan.FromSeconds(10));
        await entry.Set("value", Ct);

        Clock.Advance(TimeSpan.FromSeconds(6));
        (await entry.Get(Ct)).Should().Be("value", "a reader that allows staleness is served within the window");
        (await Client.CreateEntry<string>(entry.Key).Get(Ct)).Should().BeNull("a strict reader is not served past the ttl");

        Clock.Advance(TimeSpan.FromSeconds(10));
        (await entry.Get(Ct)).Should().BeNull("nothing is served past the stale window");
    }

    [Fact]
    public async Task A_store_tag_index_lists_no_key_whose_record_is_gone_or_no_longer_carries_the_tag()
    {
        Assert.SkipUnless(Store is ITagIndex, $"Cache provider '{Provider}' keeps no tag index; the layer keeps one in the process");
        var removed = Client.CreateEntry<string>(Key("tag-removed")).WithAbsoluteTtl(TimeSpan.FromMinutes(5)).WithTags("audit");
        var overwritten = Client.CreateEntry<string>(Key("tag-overwritten")).WithAbsoluteTtl(TimeSpan.FromMinutes(5)).WithTags("audit");
        var kept = Client.CreateEntry<string>(Key("tag-kept")).WithAbsoluteTtl(TimeSpan.FromMinutes(5)).WithTags("audit");
        await removed.Set("one", Ct);
        await overwritten.Set("two", Ct);
        await kept.Set("three", Ct);

        await removed.Remove(Ct);
        await Client.CreateEntry<string>(overwritten.Key).WithAbsoluteTtl(TimeSpan.FromMinutes(5)).WithTags("other")
            .Set("two again", Ct);

        (await Client.CountTags(["audit"], Ct)).Should().Be(1, "only the record that still carries the tag counts");
        var listed = new List<CacheKeyName>();
        await foreach (var name in ((ITagIndex)Store).Keys(TagName(_application, "audit"), Ct)) listed.Add(name);
        listed.Should().Equal([Name(_application, kept.Key)], "the walk leaves no name in the index without its record");
    }

    [Fact]
    public async Task An_expiry_sweep_removes_each_expired_record_returns_the_count_and_leaves_every_fresh_one()
    {
        Assert.SkipUnless(Store is IExpirySweep, $"Cache provider '{Provider}' keeps no record past its instant");
        var expired = Client.CreateEntry<string>(Key("sweep-expired")).WithAbsoluteTtl(TimeSpan.FromSeconds(5)).WithTags("sweep");
        var fresh = Client.CreateEntry<string>(Key("sweep-fresh")).WithAbsoluteTtl(TimeSpan.FromMinutes(10));
        await expired.Set("old", Ct);
        await fresh.Set("new", Ct);

        Clock.Advance(TimeSpan.FromSeconds(6));
        (await ((IExpirySweep)Store).RemoveExpired(Clock.GetUtcNow(), Ct)).Should().Be(1);

        (await Store.Read(Name(_application, expired.Key), Ct)).Should().BeNull("the sweep removed the expired record");
        (await Store.Read(Name(_application, fresh.Key), Ct)).Should().NotBeNull("the sweep removes nothing fresh");
        (await ((IExpirySweep)Store).RemoveExpired(Clock.GetUtcNow(), Ct)).Should().Be(0, "nothing else has expired");
        if (Store is ITagIndex index)
        {
            var listed = new List<CacheKeyName>();
            await foreach (var name in index.Keys(TagName(_application, "sweep"), Ct)) listed.Add(name);
            listed.Should().BeEmpty("a swept record's tags go with it");
        }
    }

    [Fact]
    public async Task Touch_with_no_absolute_ttl_keeps_the_entry_until_removed()
    {
        var entry = Client.CreateEntry<string>(Key("touch")).WithAbsoluteTtl(TimeSpan.FromSeconds(5));
        await entry.Set("value", Ct);

        await entry.WithOptions(options => options with { AbsoluteTtl = null }).Touch(Ct);
        Clock.Advance(TimeSpan.FromDays(30));

        (await entry.Get(Ct)).Should().Be("value");
    }

    [Fact]
    public async Task An_unreadable_record_is_a_miss_and_is_removed()
    {
        var key = Key("unreadable");
        await Store.Write(Name(_application, key), "{\"not\":\"a record\"}"u8.ToArray(), null, Ct);

        (await Client.CreateEntry<string>(key).Get(Ct)).Should().BeNull();
        (await Store.Read(Name(_application, key), Ct)).Should().BeNull("the layer removes a record it cannot read");
    }

    [Fact]
    public async Task Tags_match_whatever_their_case_and_a_flush_removes_each_tagged_entry()
    {
        var tagged = Client.CreateEntry<string>(Key("tagged")).WithAbsoluteTtl(TimeSpan.FromMinutes(5)).WithTags(" Orders ");
        var other = Client.CreateEntry<string>(Key("untagged")).WithAbsoluteTtl(TimeSpan.FromMinutes(5)).WithTags("customers");
        await tagged.Set("one", Ct);
        await other.Set("two", Ct);

        (await Client.CountTags(["ORDERS"], Ct)).Should().Be(1);
        (await Client.FlushTags(["orders"], Ct)).Should().Be(1);

        (await tagged.Get(Ct)).Should().BeNull();
        (await other.Get(Ct)).Should().Be("two");
    }

    [Fact]
    public async Task Two_applications_on_one_store_share_no_key_and_a_flush_in_one_leaves_the_other()
    {
        var otherApplication = Application("other");
        var other = await StartHost(otherApplication, Ct).ConfigureAwait(false);
        await using var otherLifetime = other.Lifetime;
        var otherClient = other.Services.GetRequiredService<ICacheClient>();
        var otherStore = StoreOf(other.Services)!;
        var key = Key("shared");

        await Client.CreateEntry<string>(key).WithAbsoluteTtl(TimeSpan.FromMinutes(5)).WithTags("shared").Set("mine", Ct);
        await otherClient.CreateEntry<string>(key).WithAbsoluteTtl(TimeSpan.FromMinutes(5)).WithTags("shared").Set("theirs", Ct);

        var mine = await Store.Read(Name(_application, key), Ct);
        var theirs = await otherStore.Read(Name(otherApplication, key), Ct);
        mine.Should().NotBeNull();
        theirs.Should().NotBeNull();
        mine!.Value.Bytes.ToArray().Should().NotEqual(theirs!.Value.Bytes.ToArray(),
            "one key bound by two applications names two records");

        (await otherClient.FlushTags(["shared"], Ct)).Should().Be(1, "a flush walks only its own application's tag");
        (await otherStore.Read(Name(otherApplication, key), Ct)).Should().BeNull();
        (await Store.Read(Name(_application, key), Ct)).Should().NotBeNull("another application's flush leaves this one");
        (await Client.CreateEntry<string>(key).Get(Ct)).Should().Be("mine");
    }

    private ICacheClient Client => _client
        ?? throw new InvalidOperationException("Cache conformance host did not initialize.");

    private ICacheStore Store => _store
        ?? throw new InvalidOperationException("Cache conformance host did not initialize.");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private ICacheStore? StoreOf(IServiceProvider services) => services.GetServices<ICacheStore>()
        .FirstOrDefault(store => string.Equals(store.Name, Provider, StringComparison.OrdinalIgnoreCase));

    private static string Application(string purpose) => $"{purpose}-{Guid.CreateVersion7():N}";
    private static CacheKeyName Name(string application, CacheKey key) => new($"{application}/k/{key.Value}");
    private static CacheKeyName TagName(string application, string tag) => new($"{application}/t/{tag}");
    private static CacheKey Key(string purpose) => new($"conformance-{purpose}-{Guid.CreateVersion7():N}");

    public sealed record SamplePayload(int Id, string Name, string[] Tags);
}
