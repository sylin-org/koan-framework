using AwesomeAssertions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Core.Model;
using Koan.Data.Core.Sorting;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Filtering;

/// <summary>
/// One field-binding owner (adapter convergence D2c2): a path on an Entity resolves through its member table, once,
/// memoized on its descriptor; sorting resolves through the same chain and keeps its own refusals.
/// </summary>
public sealed class FieldPathOwnershipSpec
{
    private sealed class Shelf : Entity
    {
        public string Title { get; set; } = "";
        public string Sealed { get; private set; } = "";
        public Spine Spine { get; set; } = new();
        public List<Spine> Spines { get; set; } = [];
        [Pii] public string Owner { get; set; } = "";
        [Secret] public string Token { get; set; } = "";
        [IgnoreStorage] public string Scratch { get; set; } = "";
    }

    private sealed class Spine
    {
        public int Height { get; set; }
    }

    [Fact]
    public void A_path_on_an_Entity_is_resolved_once_and_reads_through_the_member_table()
    {
        var first = FieldPathResolver.Resolve(typeof(Shelf), FieldPath.Of("title"));
        var second = FieldPathResolver.Resolve(typeof(Shelf), FieldPath.Of("Title"));
        var again = FieldPathResolver.Resolve(typeof(Shelf), FieldPath.Of("title"));

        first.Should().BeSameAs(again, "the descriptor memoizes the resolution");
        first.CanonicalPath!.ToString().Should().Be("Title");
        second.Members.Single().Should().BeSameAs(EntityDescriptor.For<Shelf>().RequireMember("Title").Property);

        var shelf = new Shelf { Title = "Koans", Spine = new Spine { Height = 7 } };
        first.GetValue(shelf).Should().Be("Koans");
        FieldPathResolver.Resolve(typeof(Shelf), FieldPath.Of("Spine", "Height")).GetValue(shelf).Should().Be(7,
            "a nested type that is not an Entity is reflected once, under the root's memo");
    }

    [Fact]
    public void Filtering_refuses_a_classified_member_and_records_a_write_only_one()
    {
        var classified = () => FieldPathResolver.Resolve(typeof(Shelf), FieldPath.Of("Owner"));
        classified.Should().Throw<NotSupportedException>().WithMessage("*Shelf.Owner*filtering*");

        var secret = () => Koan.Data.Core.Querying.ProjectionExpressionAnalyzer.ValidateFieldPolicy(typeof(Shelf), FieldPath.Of("Token"));
        secret.Should().Throw<InvalidOperationException>().WithMessage("*Shelf.Token*write-only*");
    }

    [Fact]
    public void Sorting_resolves_through_the_same_chain_with_its_own_refusals()
    {
        var sealedPath = MemberPathResolver.ResolveStrict<Shelf>("sealed");
        sealedPath.Members.Single().Should().BeSameAs(EntityDescriptor.For<Shelf>().RequireMember("Sealed").Property);

        var collection = MemberPathResolver.ResolveStrict<Shelf>("Spines.Height");
        collection.TraversesCollection.Should().BeTrue();
        collection.ValueType.Should().Be(typeof(int));

        var classified = () => MemberPathResolver.ResolveStrict<Shelf>("Owner");
        classified.Should().Throw<NotSupportedException>().WithMessage("*sorting on classified*");
        var unpersisted = () => MemberPathResolver.ResolveStrict<Shelf>("Scratch");
        unpersisted.Should().Throw<NotSupportedException>().WithMessage("*sorting on unpersisted*");
        var missing = () => MemberPathResolver.ResolveStrict<Shelf>("Spine.Depth");
        missing.Should().Throw<InvalidSortFieldException>().Which.FailedSegment.Should().Be("Depth");
    }
}
