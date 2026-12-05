using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Core.Capabilities;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Json.Tests.Specs.Capabilities;

public sealed class JsonCapabilitiesSpec(JsonFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<JsonFixture>(fixture, output)
{
    [Fact]
    public async Task Repository_reports_linq_and_single_replacement_bulk_writes()
    {
        RequireBackingStore();
        await using var host = await Boot();
        var data = host.Services.GetRequiredService<IDataService>();

        var repository = data.GetRepository<CapabilityProbe, string>();
        repository.Should().BeAssignableTo<IQueryRepository<CapabilityProbe, string>>();

        // D6: negotiate via DataCapabilities.For(...) bound from adapter capability interfaces + traits.
        var caps = DataCapabilities.For(repository, repository.GetType().Name);
        caps.Persistent.Should().BeTrue();
        caps.Linq.Should().BeTrue();
        caps.RawQuery.Should().BeFalse();
        caps.BulkWrite.Should().BeTrue();
        caps.BulkRemove.Should().BeTrue();
        caps.AtomicBatch.Should().BeFalse();
        caps.FastClear.Should().BeFalse();

        // The KeyValue family evaluates the whole filter AST over loaded records and declares
        // FilterSupport.Full on that basis, so the collection-element substring operator is claimed too.
        var filterSupport = caps.FilterSupport;
        filterSupport.CollectionOperators.Should().Contain(FilterOperator.HasContains);

        var published = new ClaimCapture();
        new JsonAdapterFactory().DescribeClaims(published);
        published.Capabilities.Should().Contain([
            DataCapabilityIds.QueryLinq,
            DataCapabilityIds.QueryFilter,
            DataCapabilityIds.WriteBulkUpsert,
            DataCapabilityIds.WriteBulkDelete,
            DataCapabilityIds.IsolationRowScoped,
            DataCapabilityIds.IsolationContainerScoped,
            DataCapabilityIds.IsolationDatabaseScoped
        ]);
        published.Capabilities.Should().NotContain(DataCapabilityIds.WriteAtomicBatch);

        var partition = NewPartition("capabilities");
        using var lease = Lease(partition);

        await CapabilityProbe.Upsert(new CapabilityProbe { Name = "cap" });
        var all = await CapabilityProbe.All();
        all.Should().ContainSingle(p => p.Name == "cap");
    }

    private sealed class CapabilityProbe : Entity
    {
        public string Name { get; set; } = "";
    }

    private sealed class ClaimCapture : IDataClaims
    {
        public HashSet<string> Capabilities { get; } = new(StringComparer.Ordinal);
        public IDataClaims Profile(string profile, string? qualifier = null, bool advertised = true) => this;
        public IDataClaims Capability(string capability, bool advertised = true)
        {
            if (advertised) Capabilities.Add(capability);
            return this;
        }
    }
}
