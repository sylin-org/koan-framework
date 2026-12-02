using Koan.Cache;
using Koan.Cache.Abstractions.Policies;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Cache.Topology.Specs;

/// <summary>
/// ARCH-0150 (v2.1 WP-S3): a <see cref="Guid"/>-keyed <c>[Cacheable]</c> Entity through a real <c>AddKoan()</c> host. The
/// repository decoration (<c>CacheRepositoryDecorator</c> building <c>CachedRepository&lt;TEntity, TKey&gt;</c>) and the
/// eviction coordinator (routed repository and <c>default(TKey)</c>) now reach the key type through the Entity's generated
/// operations (<c>EntityShape.Accept</c> / <c>GetRepositoryUntyped</c>) instead of <c>MakeGenericType</c> /
/// <c>MakeGenericMethod</c> / <c>Activator.CreateInstance</c> over the key. JIT always has a closed generic's code, so the
/// NativeAOT failure itself is proven by <c>scripts/aot-verify.ps1</c> and the key-close ban by
/// <see cref="CacheReflectiveGenericGuardSpec"/>; these specs pin the behaviour of the rerouted paths for a value-type key.
/// <para><c>Removed</c> counts entries the topology reported present and removed and <c>Absent</c> counts removals that
/// found nothing, so a second eviction proves the read path (the decorator) and the evict path agreed on the key.</para>
/// </summary>
public sealed class GuidKeyedEntityCacheSpec
{
    private const string InMemoryAdapter = "inmemory";
    private const string Title = "guid-cached";

    [Fact]
    public async Task Guid_keyed_cached_read_is_evicted_once_then_reported_absent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan()).StartAsync(ct);
        using var appScope = AppHost.PushScope(host.Services);
        using var route = EntityContext.With(adapter: InMemoryAdapter, partition: Guid.NewGuid().ToString("N"));

        var saved = await new GuidCachedGadget { Id = Guid.CreateVersion7(), Title = Title }.Save(ct);
        (await Data<GuidCachedGadget, Guid>.Get(saved.Id, ct))!.Title.Should().Be(Title);

        var first = await saved.Cache.Evict(ct);
        var second = await saved.Cache.Evict(ct);

        first.Removed.Should().Be(1, "the Guid-keyed read was cached through CachedRepository<GuidCachedGadget, Guid>");
        second.Removed.Should().Be(0);
        second.Absent.Should().Be(1, "the first eviction addressed the same key the cached read populated");
    }

    [Fact]
    public async Task Default_guid_identifier_is_skipped_without_cache_io()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan()).StartAsync(ct);
        using var appScope = AppHost.PushScope(host.Services);
        using var route = EntityContext.With(adapter: InMemoryAdapter, partition: Guid.NewGuid().ToString("N"));

        var eviction = await new GuidCachedGadget { Id = Guid.Empty, Title = Title }.Cache.Evict(ct);

        eviction.Enumerated.Should().Be(1);
        eviction.Skipped.Should().Be(1, "default(Guid) is the unset identifier and addresses no cache entry");
        eviction.Confirmed.Should().Be(0);
    }
}

[Cacheable]
public sealed class GuidCachedGadget : Entity<Guid>
{
    public string Title { get; set; } = "";
}
