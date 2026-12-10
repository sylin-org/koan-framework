using AwesomeAssertions;
using Koan.Data.Abstractions.Filtering;
using Xunit;

namespace Koan.Data.AI.Tests;

/// <summary>
/// Vector facets and bookkeeping ids are candidate and identity material only: a pushed filter is judged again over the
/// hydrated row, and two scopes or two types with the same short name never share an id.
/// </summary>
public sealed class VectorScopeIdentitySpec
{
    public sealed class FirstOwner { public sealed class Doc { } }

    public sealed class SecondOwner { public sealed class Doc { } }

    [Fact]
    public void A_pushed_filter_is_judged_again_over_the_hydrated_row()
    {
        // The vector still carries the facet the row had when it was embedded; the row has since moved on.
        var pushed = Filter.Eq(nameof(TestDocument.Title), "open");
        var check = VectorFilterableMetadata.HydratedCheck<TestDocument>(new FilterSplit(pushed, null));

        check.Should().NotBeNull();
        check!(new TestDocument { Title = "open" }).Should().BeTrue();
        check(new TestDocument { Title = "closed" }).Should().BeFalse();
    }

    [Fact]
    public void A_row_only_residual_is_judged_with_the_pushed_part()
    {
        var split = new FilterSplit(
            Filter.Eq(nameof(TestDocument.Title), "open"),
            Filter.Eq(nameof(TestDocument.Content), "x"));
        var check = VectorFilterableMetadata.HydratedCheck<TestDocument>(split)!;

        check(new TestDocument { Title = "open", Content = "x" }).Should().BeTrue();
        check(new TestDocument { Title = "closed", Content = "x" }).Should().BeFalse();
        check(new TestDocument { Title = "open", Content = "y" }).Should().BeFalse();
    }

    [Fact]
    public void No_filter_means_no_hydrated_check()
    {
        VectorFilterableMetadata.HydratedCheck<TestDocument>(new FilterSplit(null, null)).Should().BeNull();
    }

    [Fact]
    public void Types_sharing_a_short_name_get_distinct_bookkeeping_ids()
    {
        EmbeddingState<FirstOwner.Doc>.MakeId("1").Should().NotBe(EmbeddingState<SecondOwner.Doc>.MakeId("1"));
        VectorModelRegistry<FirstOwner.Doc>.MakeId("p").Should().NotBe(VectorModelRegistry<SecondOwner.Doc>.MakeId("p"));
    }

    [Fact]
    public void Delimiters_inside_a_value_cannot_shift_a_component_boundary()
    {
        EmbeddingScopeKey.Component("a:b").Should().NotBe(EmbeddingScopeKey.Component("a") + EmbeddingScopeKey.Component("b"));
        (EmbeddingScopeKey.Component("a") + EmbeddingScopeKey.Component("b:c"))
            .Should().NotBe(EmbeddingScopeKey.Component("a:b") + EmbeddingScopeKey.Component("c"));
    }
}
