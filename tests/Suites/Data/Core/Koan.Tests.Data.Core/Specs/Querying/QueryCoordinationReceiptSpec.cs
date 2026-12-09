using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Core.Model;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Sorting;

namespace Koan.Tests.Data.Core.Specs.Querying;

/// <summary>A store's receipt is checked against the definition it was sent; a receipt that cannot be true is refused.</summary>
public sealed class QueryCoordinationReceiptSpec
{
    [Fact]
    public void False_filter_receipt_rejects_instead_of_returning_unproved_rows()
    {
        var sent = QueryDefinition.All.Where(Filter.Eq(nameof(ProjectedEntity.Name), "kept"));
        var result = new RepositoryQueryResult<ProjectedEntity>
        {
            Items = [new ProjectedEntity { Id = "one", Name = "wrong" }],
            FilterHandled = false
        };

        var validate = () => QueryReceiptValidator.Validate(sent, result);

        validate.Should().Throw<QueryReceiptRejectedException>()
            .Which.Axis.Should().Be(QueryReceiptAxis.Filter);
    }

    [Fact]
    public void A_receipt_claiming_a_window_the_store_was_not_sent_is_rejected()
    {
        var sent = QueryDefinition.All.Where(Filter.Eq(nameof(ProjectedEntity.Name), "kept"));
        sent.HasWindow.Should().BeFalse("a store that judges no window is sent none");
        var result = new RepositoryQueryResult<ProjectedEntity>
        {
            Items = [new ProjectedEntity { Id = "one", Name = "kept" }],
            FilterHandled = true,
            WindowApplied = true
        };

        var validate = () => QueryReceiptValidator.Validate(sent, result);

        validate.Should().Throw<QueryReceiptRejectedException>()
            .Which.Axis.Should().Be(QueryReceiptAxis.Window);
    }

    [Fact]
    public void Provider_paged_count_requires_an_unpaginated_total_receipt()
    {
        var query = QueryDefinition.All.WithPagination(1, 1).WithCountStrategy(CountStrategy.Exact);
        var result = new RepositoryQueryResult<ProjectedEntity>
        {
            Items = [new ProjectedEntity { Id = "one" }],
            WindowApplied = true
        };

        var validate = () => QueryReceiptValidator.Validate(query, result);

        validate.Should().Throw<QueryReceiptRejectedException>()
            .Which.Axis.Should().Be(QueryReceiptAxis.Count);
    }

    [Fact]
    public void A_window_sent_for_a_declared_order_must_be_applied_whole()
    {
        var requested = QueryDefinition.All.WithSort<ProjectedEntity>(sort => sort.OrderBy(entity => entity.Name));
        var result = new RepositoryQueryResult<ProjectedEntity>
        {
            Items = [],
            WindowApplied = false
        };

        var validate = () => QueryReceiptValidator.Validate(requested, result);

        validate.Should().Throw<QueryReceiptRejectedException>()
            .Which.Axis.Should().Be(QueryReceiptAxis.Window);
    }

    [Fact]
    public void A_page_larger_than_the_take_the_store_applied_is_rejected()
    {
        var requested = QueryDefinition.All
            .WithSort<ProjectedEntity>(sort => sort.OrderBy(entity => entity.Id))
            .WithPagination(1, 1);
        var result = new RepositoryQueryResult<ProjectedEntity>
        {
            Items = [new ProjectedEntity { Id = "one" }, new ProjectedEntity { Id = "two" }],
            WindowApplied = true
        };

        var validate = () => QueryReceiptValidator.Validate(requested, result);

        validate.Should().Throw<QueryReceiptRejectedException>()
            .Which.Axis.Should().Be(QueryReceiptAxis.Bound);
    }

    private sealed class ProjectedEntity : Entity<string>
    {
        public override string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Secret { get; set; } = string.Empty;
    }
}
