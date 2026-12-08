using Koan.Data.Core.Model;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Model;

public sealed class EntityDescriptorFacetSpec
{
    [Fact]
    public void A_facet_compiles_once_per_entity_type_and_is_cached()
    {
        var descriptor = EntityDescriptor.For<FacetEntity>();

        var first = descriptor.Facet<CountingFacet>();
        var second = descriptor.Facet<CountingFacet>();

        Assert.Same(first, second);
        Assert.Equal(1, first.Compiles);
        Assert.Same(descriptor, first.Descriptor);
    }

    [Fact]
    public void Facets_are_per_descriptor()
    {
        Assert.NotSame(
            EntityDescriptor.For<FacetEntity>().Facet<CountingFacet>(),
            EntityDescriptor.For<OtherFacetEntity>().Facet<CountingFacet>());
    }

    private sealed class CountingFacet : IEntityFacet
    {
        public int Compiles { get; private set; }
        public EntityDescriptor? Descriptor { get; private set; }

        public void Compile(EntityDescriptor descriptor)
        {
            Compiles++;
            Descriptor = descriptor;
        }
    }

    private sealed class FacetEntity : Entity;

    private sealed class OtherFacetEntity : Entity;
}
