using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Koan.Tests.Data.Core.Support;

namespace Koan.Tests.Data.Core.Specs.Entities;

public sealed class EntityShapeGuardSpec
{
    [Fact]
    public void Own_root_passes()
    {
        var act = () => EntityRootDescriptor.For(typeof(GoodRoot));
        act.Should().NotThrow();
    }

    [Fact]
    public void Abstract_base_siblings_are_independent_roots()
    {
        var a = EntityRootDescriptor.For(typeof(SiblingA));
        var b = EntityRootDescriptor.For(typeof(SiblingB));

        a.RootType.Should().Be(typeof(SiblingA));
        a.IsRoot.Should().BeTrue();
        a.IsVariant.Should().BeFalse();

        b.RootType.Should().Be(typeof(SiblingB));
        b.IsRoot.Should().BeTrue();
        b.IsVariant.Should().BeFalse();
    }

    [Fact]
    public void Plain_concrete_and_multilevel_inheritance_resolve_highest_concrete_root()
    {
        var anime = EntityRootDescriptor.For(typeof(PolymorphicEntityTestMedia.Anime));
        var special = EntityRootDescriptor.For(typeof(PolymorphicEntityTestMedia.SpecialAnime));

        anime.RootType.Should().Be(typeof(PolymorphicEntityTestMedia));
        anime.IsVariant.Should().BeTrue();

        special.RootType.Should().Be(typeof(PolymorphicEntityTestMedia));
        special.IsVariant.Should().BeTrue();
    }

    [Fact]
    public void Plain_concrete_variant_passes_for_custom_key()
    {
        var descriptor = EntityRootDescriptor.For(typeof(PolymorphicIntEntityTestRoot.Variant));

        descriptor.RootType.Should().Be(typeof(PolymorphicIntEntityTestRoot));
        descriptor.KeyType.Should().Be(typeof(int));
        descriptor.IsVariant.Should().BeTrue();
    }

    [Fact]
    public void Case_colliding_public_properties_throw_with_one_rename_correction()
    {
        var act = () => EntityRootDescriptor.For(typeof(CaseCollidingRoot));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*CaseCollidingRoot*")
            .WithMessage("*'Id'*")
            .WithMessage("*'id'*")
            .WithMessage("*Rename one property*");
    }

    private sealed class GoodRoot : Entity { public string? Tag { get; set; } }
#pragma warning disable KOAN011 // Intentional fixture proving runtime case-collision rejection
    private sealed class CaseCollidingRoot : Entity { public string? id { get; set; } }
#pragma warning restore KOAN011

    private abstract class ShapeBase : Entity { public string? Shared { get; set; } }
    private sealed class SiblingA : ShapeBase { }
    private sealed class SiblingB : ShapeBase { public string? Extra { get; set; } }

}
