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
