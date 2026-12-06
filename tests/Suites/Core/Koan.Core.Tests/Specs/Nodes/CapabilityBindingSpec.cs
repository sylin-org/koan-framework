using Koan.Core.Capabilities;

namespace Koan.Tests.Core.Unit.Specs.Nodes;

/// <summary>The capability binding of core layer 4: read once, one typed reference per implemented interface.</summary>
public sealed class CapabilityBindingSpec
{
    [Fact]
    public void A_binding_over_a_type_implementing_two_of_three_interfaces_exposes_exactly_two()
    {
        var adapter = new TwoOfThree();

        var binding = CapabilityBinding.Of(adapter);

        binding.Interfaces.Should().BeEquivalentTo([typeof(IReads), typeof(IWrites)]);
        binding.Get<IReads>().Should().BeSameAs(adapter);
        binding.Get<IWrites>().Should().BeSameAs(adapter);
        binding.Get<ISearches>().Should().BeNull();
        binding.Has(typeof(IWrites)).Should().BeTrue();
        binding.Has(typeof(ISearches)).Should().BeFalse();
    }

    [Fact]
    public void The_binding_of_nothing_has_no_capability()
    {
        CapabilityBinding.None.Interfaces.Should().BeEmpty();
        CapabilityBinding.None.Get<IReads>().Should().BeNull();
    }

    [Fact]
    public void A_composed_capability_source_exposes_primary_interfaces_and_only_bound_facets()
    {
        var facet = new SearchFacet();
        var withSearch = new ComposedAdapter(facet);
        var withoutSearch = new ComposedAdapter(null);

        var boundWith = CapabilityBinding.Of(withSearch);
        var boundWithout = CapabilityBinding.Of(withoutSearch);

        boundWith.Interfaces.Should().BeEquivalentTo([typeof(IReads), typeof(ISearches)]);
        boundWith.Get<IReads>().Should().BeSameAs(withSearch);
        boundWith.Get<ISearches>().Should().BeSameAs(facet);
        boundWith.Get<IWrites>().Should().BeNull();
        boundWith.Has(typeof(ICapabilitySource)).Should().BeFalse();

        boundWithout.Interfaces.Should().BeEquivalentTo([typeof(IReads)]);
        boundWithout.Get<IReads>().Should().BeSameAs(withoutSearch);
        boundWithout.Get<ISearches>().Should().BeNull();
    }

    private sealed class SearchFacet : ISearches
    {
        public string Search(string text) => text;
    }

    private sealed class ComposedAdapter : IReads, ICapabilitySource
    {
        public ComposedAdapter(ISearches? search)
        {
            Capabilities = CapabilityBinding.Build(this, builder =>
            {
                if (search is not null) builder.Add(search);
            });
        }

        public CapabilityBinding Capabilities { get; }
        public string Read() => "value";
    }

    private interface IReads
    {
        string Read();
    }

    private interface IWrites
    {
        void Write(string value);
    }

    private interface ISearches
    {
        string Search(string text);
    }

    private sealed class TwoOfThree : IReads, IWrites
    {
        public string Read() => "value";

        public void Write(string value)
        {
        }
    }
}
