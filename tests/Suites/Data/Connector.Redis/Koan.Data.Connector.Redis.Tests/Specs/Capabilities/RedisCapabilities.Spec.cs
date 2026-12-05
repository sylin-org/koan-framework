using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Redis.Tests.Specs.Capabilities;

public sealed class RedisCapabilitiesSpec(RedisFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<RedisFixture>(fixture, output)
{
    [Fact]
    public async Task Repository_reports_linq_and_fast_remove_capabilities()
    {
        RequireBackingStore();
        await using var host = await Boot();
        var data = host.Services.GetRequiredService<IDataService>();

        var repository = data.GetRepository<CapabilityProbe, string>();
        repository.Should().BeAssignableTo<IQueryRepository<CapabilityProbe, string>>();

        // D6: negotiate via DataCapabilities.For(...).
        var caps = DataCapabilities.For(repository, repository.GetType().Name);
        caps.Linq.Should().BeTrue();
        caps.RawQuery.Should().BeFalse();
        caps.FastClear.Should().BeTrue();
        caps.NativeExpiry.Should().BeTrue(); // DATA-0101 native key TTL
        caps.BulkWrite.Should().BeTrue();
        caps.BulkRemove.Should().BeTrue();
        caps.ConditionalReplace.Should().BeTrue();
        caps.AtomicBatch.Should().BeFalse();
        caps.BoundedPaging.Should().BeFalse();

        // The Redis scan posture evaluates the whole filter AST over materialized records, so
        // FilterSupport.Full must include the collection-element substring operator too.
        var filterSupport = caps.FilterSupport;
        filterSupport.CollectionOperators.Should().Contain(FilterOperator.HasContains);

        var partition = NewPartition();
        using var lease = Lease(partition);

        await CapabilityProbe.Upsert(new CapabilityProbe { Name = "cap" });
        var all = await CapabilityProbe.All();
        all.Should().ContainSingle(p => p.Name == "cap");
    }

    private sealed class CapabilityProbe : Entity
    {
        public string Name { get; set; } = "";
    }
}
