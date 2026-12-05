using Koan.Core.Capabilities;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.AdapterSurface.TestKit;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Firebird.Tests.Specs;

/// <summary>
/// The honesty contract, locked as behavior: the adapter announces the capabilities a real
/// Firebird 5 store honors (including bounded ROWS paging via RelationalRepositoryBase), while
/// filter support carries no collection operators because no JSON functions exist to lower them.
/// </summary>
public sealed class FirebirdCapabilityTruthSpec(FirebirdFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<FirebirdFixture>(fixture, output)
{
    [Fact]
    public async Task Declared_capabilities_match_what_the_store_can_honor()
    {
        RequireBackingStore();
        await using var host = await Boot();
        var repo = host.Services.GetRequiredService<IDataService>().GetRepository<ConvergenceWidget, string>();
        var caps = DataCapabilities.For(repo, repo.GetType().Name);

        caps.Query.Should().BeTrue();
        caps.RowScoped.Should().BeTrue();
        caps.ContainerScoped.Should().BeTrue();
        caps.DatabaseScoped.Should().BeTrue();
        caps.AtomicBatch.Should().BeTrue();
        caps.ConditionalDelete.Should().BeTrue();
        caps.InsertOnly.Should().BeTrue();
        caps.BoundedPaging.Should().BeTrue(
            "FirebirdRepository inherits RelationalRepositoryBase and pushes ROWS bounded candidate queries");

        var support = caps.FilterSupport;
        support.CollectionOperators.Should().BeEmpty(
            "Firebird has no JSON functions; collection operators must ride the declared floor");
        support.ScalarOperators.Should().Contain(FilterOperator.Eq);
        support.NestedPaths.Should().BeFalse();
    }
}
