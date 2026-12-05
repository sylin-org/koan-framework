using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Mongo.Tests.Specs.Capabilities;

public sealed class MongoCapabilitiesSpec(MongoFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<MongoFixture>(fixture, output)
{
    [Fact]
    public async Task Repository_reports_expected_capabilities()
    {
        RequireBackingStore();
        await using var host = await Boot();
        var data = host.Services.GetRequiredService<IDataService>();

        var repo = data.GetRepository<CapabilityProbe, string>();
        repo.Should().BeAssignableTo<IQueryRepository<CapabilityProbe, string>>();

        // D6: negotiate via DataCapabilities.For(...).
        var caps = DataCapabilities.For(repo, repo.GetType().Name);
        caps.Linq.Should().BeTrue();
        caps.RawQuery.Should().BeFalse();
        caps.BulkWrite.Should().BeTrue();
        caps.BulkRemove.Should().BeTrue();
        caps.AtomicBatch.Should().BeFalse();
        caps.FastClear.Should().BeFalse();

        // Mongo lowers collection-element substring natively ($elemMatch + $regex) and says so.
        var filterSupport = caps.FilterSupport;
        filterSupport.CollectionOperators.Should().Contain(FilterOperator.HasContains);
        filterSupport.SupportsSameIdIn.Should().BeTrue();

        var partition = NewPartition();
        using var lease = Lease(partition);

        await CapabilityProbe.Upsert(new CapabilityProbe { Name = "cap" });
        var count = await CapabilityProbe.Count.Exact();
        count.Should().Be(1);
    }

    private sealed class CapabilityProbe : Entity
    {
        public string Name { get; set; } = "";
    }
}
