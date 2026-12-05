using Koan.Core;
using Koan.Data.Core.Relationships;
using Microsoft.Extensions.Configuration;

namespace Koan.Tests.Canon.Unit.Specs.Metadata;

public sealed class CanonRelationshipMetadataSpec
{
    [Fact]
    public void Parent_relationships_are_discovered()
    {
        var service = Service();

        var parents = service.GetParentRelationships(typeof(OrderLine));

        parents.Should().ContainSingle();
        var parent = parents[0];
        parent.PropertyName.Should().Be(nameof(OrderLine.OrderId));
        parent.ParentType.Should().Be(typeof(Order));

    }

    [Fact]
    public void Child_relationships_are_the_host_catalogs()
    {
        var service = Service();
        var children = service.GetChildRelationships(typeof(Order));

        children.Should().Contain(tuple => tuple.ReferenceProperty == nameof(OrderLine.OrderId) && tuple.ChildType == typeof(OrderLine));
    }

    // The catalog AddKoanDataCore() registers: built at composition from every declared Entity, it inverts the [Parent]
    // members into child edges.
    private static IRelationshipMetadata Service()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddKoanCore();
        services.AddKoanDataCore();
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IRelationshipMetadata>();
    }

    [Canon]
    internal sealed class Order : CanonEntity
    {
        [MatchKey]
        public string OrderNumber { get; set; } = "";
    }

    internal sealed class OrderLine : CanonEntity
    {
        [MatchKey]
        public string LineNumber { get; set; } = "";

        [Parent(typeof(Order))]
        public string OrderId { get; set; } = "";
    }

}
