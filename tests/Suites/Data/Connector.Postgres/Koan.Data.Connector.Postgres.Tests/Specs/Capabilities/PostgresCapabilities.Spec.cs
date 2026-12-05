using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Core.Capabilities;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Postgres.Tests.Specs.Capabilities;

public sealed class PostgresCapabilitiesSpec(PostgresFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<PostgresFixture>(fixture, output)
{
    [Fact]
    public async Task Repository_reports_expected_capabilities()
    {
        RequireBackingStore();
        await using var host = await Boot();
        var data = host.Services.GetRequiredService<IDataService>();

        var repo = data.GetRepository<CapabilityProbe, string>();
        repo.Should().BeAssignableTo<IQueryRepository<CapabilityProbe, string>>();
        repo.Should().BeAssignableTo<IRawQueryRepository<CapabilityProbe, string>>();

        // D6: negotiate via DataCapabilities.For(...).
        var caps = DataCapabilities.For(repo, repo.GetType().Name);
        caps.Linq.Should().BeTrue();
        caps.RawQuery.Should().BeTrue();
        caps.AtomicBatch.Should().BeTrue();
        caps.BulkRemove.Should().BeTrue();
        caps.FastClear.Should().BeTrue();
        caps.BulkWrite.Should().BeTrue();

        // Postgres lowers collection-element substring natively (jsonb_array_elements_text LIKE) and says so.
        var filterSupport = caps.FilterSupport;
        filterSupport.CollectionOperators.Should().Contain(FilterOperator.HasContains);

        var factory = new PostgresAdapterFactory();
        factory.ReferenceIdentities.Should().Contain("Koan.Data.Connector.Postgres");
        var published = new ClaimCapture();
        factory.DescribeClaims(published);
        published.Capabilities.Should().Contain([
            DataCapabilityIds.QueryLinq,
            DataCapabilityIds.QueryString,
            DataCapabilityIds.QueryFilter,
            DataCapabilityIds.WriteAtomicBatch,
            DataCapabilityIds.WriteConditionalReplace,
            DataCapabilityIds.IsolationRowScoped,
            DataCapabilityIds.IsolationContainerScoped,
            DataCapabilityIds.IsolationDatabaseScoped
        ]);

        var partition = NewPartition();
        using var lease = Lease(partition);

        await CapabilityProbe.Upsert(new CapabilityProbe { Name = "cap" });
        var count = await CapabilityProbe.Count.Exact();
        count.Should().Be(1);

        var linqQuery = await CapabilityProbe.Query(p => p.Name == "cap");
        linqQuery.Should().ContainSingle();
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
