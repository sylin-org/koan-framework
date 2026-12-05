using System;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.InMemory.Tests.Specs.Capabilities;

public sealed class InMemoryCapabilitiesSpec(InMemoryFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<InMemoryFixture>(fixture, output)
{
    [Fact]
    public async Task Repository_reports_only_realized_query_and_write_capabilities()
    {
        RequireBackingStore();
        await using var host = await Boot();

        var data = host.Services.GetRequiredService<IDataService>();
        var repo = data.GetRepository<CapabilityProbe, string>();
        var queryRepo = repo.Should().BeAssignableTo<IQueryRepository<CapabilityProbe, string>>().Which;

        // D6: negotiate via DataCapabilities.For(...) bound from adapter capability interfaces + traits.
        var caps = DataCapabilities.For(repo, repo.GetType().Name);
        caps.Persistent.Should().BeFalse();
        caps.Linq.Should().BeTrue();
        caps.RawQuery.Should().BeFalse();
        caps.BulkRead.Should().BeTrue();
        caps.BulkWrite.Should().BeTrue();
        caps.BulkRemove.Should().BeTrue();
        caps.FastCount.Should().BeTrue();
        caps.FastClear.Should().BeTrue();
        caps.AtomicBatch.Should().BeFalse();

        // The KeyValue family evaluates the whole filter AST over loaded records and declares
        // FilterSupport.Full on that basis, so the collection-element substring operator is claimed too.
        var filterSupport = caps.FilterSupport;
        filterSupport.CollectionOperators.Should().Contain(FilterOperator.HasContains);

        var published = new ClaimCapture();
        new InMemoryAdapterFactory().DescribeClaims(published);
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

        var batch = CapabilityProbe.Batch();
        batch.IsAtomic.Should().BeFalse();
        batch.ReportsItemOutcomes.Should().BeFalse();
        batch.Add(new CapabilityProbe { Name = "must-not-commit" });
        await FluentActions.Invoking(() => batch.Save(new BatchOptions(RequireAtomic: true)))
            .Should().ThrowAsync<NotSupportedException>()
            .WithMessage("*does not expose a proved native atomic batch boundary*");
        (await CapabilityProbe.Count.Exact()).Should().Be(0);

        await CapabilityProbe.Upsert(new CapabilityProbe { Name = "cap" });

        var pageOnly = await queryRepo.Query(
            QueryDefinition.All.WithPagination(1, 1).WithCountStrategy(null));
        pageOnly.TotalCount.Should().BeNull("numbered paging alone does not request a total");

        var countedPage = await queryRepo.Query(
            QueryDefinition.All.WithPagination(1, 1).WithCountStrategy(CountStrategy.Exact));
        countedPage.TotalCount.Should().Be(1);

        var count = await CapabilityProbe.Count.Exact();
        count.Should().Be(1);
    }

    private sealed class CapabilityProbe : Entity
    {
        public string Name { get; set; } = "";
        public DateTimeOffset ObservedAt { get; set; }
    }

    [Fact]
    public async Task Conditional_delete_uses_query_equality_while_replacement_compares_the_observed_value()
    {
        RequireBackingStore();
        await using var host = await Boot();
        using var partition = Lease(NewPartition("conditional-date-offset"));
        var ct = TestContext.Current.CancellationToken;
        var observed = new DateTimeOffset(2026, 11, 3, 4, 0, 0, TimeSpan.FromHours(2));
        var sameInstant = observed.ToUniversalTime();
        var saved = await new CapabilityProbe { Name = "original", ObservedAt = observed }.Save(ct);
        var guard = Filter.Eq(nameof(CapabilityProbe.ObservedAt), sameInstant);
        var repo = host.Services.GetRequiredService<IDataService>().GetRepository<CapabilityProbe, string>();

        var replace = (IConditionalWriteRepository<CapabilityProbe, string>)repo;
        (await replace.ConditionalReplace(new CapabilityProbe { Id = saved.Id, Name = "changed" }, guard, ct)).Should().BeFalse();
        (await CapabilityProbe.Get(saved.Id, ct))!.Name.Should().Be("original");

        var remove = (IConditionalDeleteRepository<CapabilityProbe, string>)repo;
        (await remove.ConditionalDelete(saved.Id, guard, ct)).Should().BeTrue();
        (await CapabilityProbe.Get(saved.Id, ct)).Should().BeNull();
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
