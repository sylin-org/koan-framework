using AwesomeAssertions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Vector.Querying;
using Xunit;

namespace Koan.Data.Filtering.Tests.Specs;

/// <summary>
/// V6 filter planning: <see cref="VectorFilterCoordinator.Plan"/> splits pushable predicates from
/// unpushable residuals so <c>VectorSearchOrchestrator</c> can evaluate residuals over widening candidates.
/// </summary>
public sealed class VectorFilterCoordinatorSpecs
{
    private static readonly FilterSupport ScalarOnly =
        FilterSupport.Uniform(nestedPaths: true, ignoreCase: false,
            FilterOperator.Eq, FilterOperator.Ne, FilterOperator.Gt, FilterOperator.Gte,
            FilterOperator.Lt, FilterOperator.Lte, FilterOperator.In, FilterOperator.Nin);

    [Fact]
    public void Null_filter_returns_empty_split()
    {
        var split = VectorFilterCoordinator.Plan(null, ScalarOnly);
        split.Pushable.Should().BeNull();
        split.Residual.Should().BeNull();
    }

    [Fact]
    public void Fully_pushable_filter_returns_all_in_pushable_and_no_residual()
    {
        var f = Filter.Eq("tenant", "acme");
        var split = VectorFilterCoordinator.Plan(f, ScalarOnly);
        split.Pushable.Should().BeSameAs(f);
        split.Residual.Should().BeNull();
    }

    [Fact]
    public void Unsupported_operator_moves_to_residual()
    {
        var f = Filter.On(FieldPath.Of("name"), FilterOperator.Contains, FilterValue.Of("x"));
        var split = VectorFilterCoordinator.Plan(f, ScalarOnly);
        split.Pushable.Should().BeNull();
        split.Residual.Should().Be(f);
    }

    [Fact]
    public void Partial_conjunction_splits_pushable_and_residual()
    {
        var eq = Filter.Eq("tenant", "acme");
        var contains = Filter.On(FieldPath.Of("name"), FilterOperator.Contains, FilterValue.Of("x"));
        var f = Filter.All(eq, contains);

        var split = VectorFilterCoordinator.Plan(f, ScalarOnly);
        split.Pushable.Should().Be(eq);
        split.Residual.Should().Be(contains);
    }

    [Fact]
    public void Disjunction_with_one_unsupported_leaf_moves_wholesale_to_residual()
    {
        var f = Filter.Any(
            Filter.Eq("tenant", "acme"),
            Filter.On(FieldPath.Of("name"), FilterOperator.Contains, FilterValue.Of("x")));

        var split = VectorFilterCoordinator.Plan(f, ScalarOnly);
        split.Pushable.Should().BeNull();
        split.Residual.Should().Be(f);
    }

    [Fact]
    public void ClrFilter_moves_to_residual()
    {
        System.Linq.Expressions.Expression<Func<int, bool>> e = i => i > 0;
        var f = new ClrFilter(e);

        var split = VectorFilterCoordinator.Plan(f, ScalarOnly);
        split.Pushable.Should().BeNull();
        split.Residual.Should().BeSameAs(f);
    }

    [Fact]
    public void IgnoreCase_node_moves_to_residual_when_capability_lacks_it()
    {
        var f = ((FieldFilter)Filter.On(FieldPath.Of("name"), FilterOperator.Eq, FilterValue.Of("acme")))
            with { IgnoreCase = true };

        var split = VectorFilterCoordinator.Plan(f, ScalarOnly);
        split.Pushable.Should().BeNull();
        split.Residual.Should().Be(f);
    }

    [Fact]
    public void IgnoreCase_node_pushes_when_capability_allows_it()
    {
        var caps = FilterSupport.Uniform(nestedPaths: true, ignoreCase: true, FilterOperator.Eq);
        var f = (FieldFilter)Filter.On(FieldPath.Of("name"), FilterOperator.Eq, FilterValue.Of("acme")) with { IgnoreCase = true };

        var split = VectorFilterCoordinator.Plan(f, caps);
        split.Pushable.Should().BeSameAs(f);
        split.Residual.Should().BeNull();
    }

    [Fact]
    public void Structural_negation_moves_to_residual_when_provider_lacks_SupportsNegation()
    {
        var caps = ScalarOnly with { SupportsNegation = false };
        var f = Filter.Negate(Filter.Eq("category", "legal"));

        var split = VectorFilterCoordinator.Plan(f, caps);
        split.Pushable.Should().BeNull();
        split.Residual.Should().Be(f);
    }
}
