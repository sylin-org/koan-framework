using Koan.Core.Diagnostics;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Tests.Data.Core.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Querying;

[Collection(nameof(ProjectionsAndAggregatesSpec))]
[CollectionDefinition(nameof(ProjectionsAndAggregatesSpec), DisableParallelization = true)]
public sealed class ProjectionsAndAggregatesSpec
{
    [DataAdapter("inmemory")]
    public sealed class LedgerItem : Entity
    {
        public string Category { get; set; } = "";
        public int Count { get; set; }
        public int? OptionalCount { get; set; }
        public long BigCount { get; set; }
        public float Ratio { get; set; }
        public double Weight { get; set; }
        public decimal Amount { get; set; }
        public decimal? Discount { get; set; }
        public bool Active { get; set; }

        [Secret]
        public string ApiSecret { get; set; } = "";

        [Pii]
        public string EncryptedNote { get; set; } = "";
    }

    [DataAdapter("sqlite")]
    public sealed class StreamLedgerItem : Entity
    {
        public string Name { get; set; } = "";
        public decimal Price { get; set; }
        public bool Active { get; set; }
    }

    private sealed record LedgerSummaryDto(string Id, string Category, decimal Amount);

    [Fact]
    public async Task Select_supports_ToList_First_Page_FirstPage_Stream_and_refuses_Secret()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(includeSqlite: true);
        using var partition = runtime.UsePartition();

        await new LedgerItem { Id = "l-1", Category = "books", Count = 2, Amount = 10.50m, Active = true, ApiSecret = "s1" }.Save();
        await new LedgerItem { Id = "l-2", Category = "books", Count = 4, Amount = 20.00m, Active = true, ApiSecret = "s2" }.Save();
        await new LedgerItem { Id = "l-3", Category = "games", Count = 1, Amount = 50.00m, Active = false, ApiSecret = "s3" }.Save();

        // Direct await & ToList
        var activeDtos = await LedgerItem.Where(x => x.Active)
            .Sort("Amount")
            .Select(x => new LedgerSummaryDto(x.Id, x.Category, x.Amount));
        activeDtos.Select(d => d.Id).Should().Equal("l-1", "l-2");
        activeDtos[0].Amount.Should().Be(10.50m);

        // Static TEntity.Select
        var allCategories = await LedgerItem.Select(x => x.Category).ToList();
        allCategories.Should().BeEquivalentTo(["books", "books", "games"]);

        // First
        var topDto = await LedgerItem.Where(x => x.Active).Sort("-Amount").Select(x => new { x.Id, x.Amount }).First();
        topDto.Should().NotBeNull();
        topDto!.Id.Should().Be("l-2");

        var missingDto = await LedgerItem.Where(x => x.Category == "missing").Select(x => x.Category).First();
        missingDto.Should().BeNull();

        // Page & FirstPage
        var firstPage = await LedgerItem.Where(x => x.Active).Sort("Amount").Select(x => x.Id).FirstPage(1);
        firstPage.Should().Equal("l-1");

        var secondPage = await LedgerItem.Where(x => x.Active).Sort("Amount").Select(x => x.Id).Page(2, 1);
        secondPage.Should().Equal("l-2");

        // [Secret] refusal
        Action secretProject = () => LedgerItem.Select(x => x.ApiSecret);
        secretProject.Should().Throw<InvalidOperationException>();

        Action secretNestedAnon = () => LedgerItem.Where(x => x.Active).Select(x => new { x.Category, x.ApiSecret });
        secretNestedAnon.Should().Throw<InvalidOperationException>();

        // Stream on provider-bounded store (sqlite)
        await new StreamLedgerItem { Id = "s-1", Name = "Alpha", Price = 10m, Active = true }.Save();
        await new StreamLedgerItem { Id = "s-2", Name = "Beta", Price = 20m, Active = true }.Save();
        await new StreamLedgerItem { Id = "s-3", Name = "Gamma", Price = 30m, Active = false }.Save();

        var streamed = new List<string>();
        await foreach (var label in StreamLedgerItem.Where(x => x.Active).Sort("Price").Select(x => $"{x.Name}:{x.Price}").Stream(batchSize: 1))
        {
            streamed.Add(label);
        }
        streamed.Should().Equal("Alpha:10", "Beta:20");
    }

    [Fact]
    public async Task Exists_Sum_Avg_Min_Max_evaluate_scoped_and_empty_sets_with_LINQ_semantics()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync();
        using var partition = runtime.UsePartition();
        var facts = runtime.Services.GetRequiredService<IKoanRuntimeFacts>();

        // Empty-set checks before inserting rows
        (await LedgerItem.Exists()).Should().BeFalse();
        (await LedgerItem.Exists(x => x.Active)).Should().BeFalse();
        (await LedgerItem.Sum(x => x.Count)).Should().Be(0);
        (await LedgerItem.Sum(x => x.OptionalCount)).Should().Be(0);
        (await LedgerItem.Sum(x => x.Amount)).Should().Be(0m);
        (await LedgerItem.Sum(x => x.Discount)).Should().Be(0m);

        (await LedgerItem.Avg(x => x.OptionalCount)).Should().BeNull();
        (await LedgerItem.Avg(x => x.Discount)).Should().BeNull();
        (await LedgerItem.Min(x => x.OptionalCount)).Should().BeNull();
        (await LedgerItem.Max(x => x.Category)).Should().BeNull();

        await FluentActions.Awaiting(() => LedgerItem.Avg(x => x.Count)).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Awaiting(() => LedgerItem.Avg(x => x.Amount)).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Awaiting(() => LedgerItem.Min(x => x.Count)).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Awaiting(() => LedgerItem.Max(x => x.Amount)).Should().ThrowAsync<InvalidOperationException>();

        // Seed rows
        await new LedgerItem
        {
            Id = "a-1",
            Category = "alpha",
            Count = 2,
            OptionalCount = 10,
            BigCount = 100L,
            Ratio = 1.5f,
            Weight = 2.0,
            Amount = 10.50m,
            Discount = 1.50m,
            Active = true
        }.Save();
        await new LedgerItem
        {
            Id = "a-2",
            Category = "beta",
            Count = 4,
            OptionalCount = null,
            BigCount = 200L,
            Ratio = 2.5f,
            Weight = 4.0,
            Amount = 20.50m,
            Discount = null,
            Active = true
        }.Save();
        await new LedgerItem
        {
            Id = "a-3",
            Category = "zeta",
            Count = 10,
            OptionalCount = 50,
            BigCount = 500L,
            Ratio = 5.0f,
            Weight = 8.0,
            Amount = 99.00m,
            Discount = 9.00m,
            Active = false
        }.Save();

        (await LedgerItem.Exists()).Should().BeTrue();
        (await LedgerItem.Exists(x => x.Active)).Should().BeTrue();
        (await LedgerItem.Where(x => x.Category == "missing").Exists()).Should().BeFalse();

        // Scoped aggregates
        (await LedgerItem.Where(x => x.Active).Sum(x => x.Count)).Should().Be(6);
        (await LedgerItem.Where(x => x.Active).Sum(x => x.OptionalCount)).Should().Be(10);
        (await LedgerItem.Where(x => x.Active).Sum(x => x.BigCount)).Should().Be(300L);
        (await LedgerItem.Where(x => x.Active).Sum(x => x.Ratio)).Should().Be(4.0f);
        (await LedgerItem.Where(x => x.Active).Sum(x => x.Weight)).Should().Be(6.0);
        (await LedgerItem.Where(x => x.Active).Sum(x => x.Amount)).Should().Be(31.00m);
        (await LedgerItem.Where(x => x.Active).Sum(x => x.Discount)).Should().Be(1.50m);

        (await LedgerItem.Where(x => x.Active).Avg(x => x.Count)).Should().Be(3.0);
        (await LedgerItem.Where(x => x.Active).Avg(x => x.OptionalCount)).Should().Be(10.0);
        (await LedgerItem.Where(x => x.Active).Avg(x => x.Amount)).Should().Be(15.50m);
        (await LedgerItem.Where(x => x.Active).Avg(x => x.Ratio)).Should().Be(2.0f);

        (await LedgerItem.Where(x => x.Active).Min(x => x.Count)).Should().Be(2);
        (await LedgerItem.Where(x => x.Active).Max(x => x.Count)).Should().Be(4);
        (await LedgerItem.Where(x => x.Active).Min(x => x.Category)).Should().Be("alpha");
        (await LedgerItem.Where(x => x.Active).Max(x => x.Category)).Should().Be("beta");

        // Non-matching scope uses empty-set semantics
        (await LedgerItem.Where(x => x.Category == "none").Sum(x => x.Amount)).Should().Be(0m);
        (await LedgerItem.Where(x => x.Category == "none").Avg(x => x.Discount)).Should().BeNull();
        await FluentActions.Awaiting(() => LedgerItem.Where(x => x.Category == "none").Min(x => x.Count))
            .Should().ThrowAsync<InvalidOperationException>();

        // Classified & Secret fields are refused on aggregates
        await FluentActions.Awaiting(() => LedgerItem.Min(x => x.ApiSecret)).Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Awaiting(() => LedgerItem.Min(x => x.EncryptedNote)).Should().ThrowAsync<NotSupportedException>();

        // Fallback fact emitted when running on non-IAggregateRepository store
        facts.Current.Facts.Should().Contain(f => f.Code == Koan.Data.Core.Infrastructure.Constants.Diagnostics.Codes.QueryFallback);
    }
}
