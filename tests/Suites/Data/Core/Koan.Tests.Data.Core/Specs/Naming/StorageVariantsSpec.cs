using System;
using System.Threading;
using AwesomeAssertions;
using Koan.Core.Naming;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core.Model;
using Koan.Data.Core.Naming;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Naming;

/// <summary>
/// Data 3: an Entity's storage variants on one store issue each name once. The store's capability is read once, a
/// variant's name is composed on its first use and read after, each partition is its own variant, and at most the
/// configured number of variants is held besides the default. A name no variant serves is composed now, unmemoized.
/// </summary>
public sealed class StorageVariantsSpec
{
    public sealed class Widget : Entity
    {
        public string Name { get; set; } = "";
    }

    public sealed class Gadget : Entity { }

    [Fact]
    public void A_variant_is_issued_once_and_read_after()
    {
        var store = new Store();
        var variants = Variants(store);

        var first = variants.Variant("alpha");
        var second = variants.Variant("alpha");

        second.Should().BeSameAs(first);
        first.Container.Value.Should().Be("base#alpha");
        store.Anchors.Should().Be(1);
        store.Capabilities.Should().Be(1);
    }

    [Fact]
    public void Each_partition_is_its_own_variant_under_one_capability_read()
    {
        var store = new Store();
        var variants = Variants(store);

        variants.Variant("alpha").Container.Value.Should().Be("base#alpha");
        variants.Variant("beta").Container.Value.Should().Be("base#beta");
        variants.Variant(null).Container.Value.Should().Be("base");

        store.Anchors.Should().Be(3);
        store.Capabilities.Should().Be(1);
    }

    [Fact]
    public void Blank_partitions_are_the_default_variant()
    {
        var variants = Variants(new Store());

        var none = variants.Variant(null);
        variants.Variant("").Should().BeSameAs(none);
        variants.Variant("   ").Should().BeSameAs(none);
    }

    [Fact]
    public void At_most_capacity_variants_are_held_besides_the_default()
    {
        var store = new Store();
        var variants = Variants(store, capacity: 1);

        variants.Variant(null);
        variants.Variant("alpha");
        variants.Variant("beta");
        variants.Variant(null);
        variants.Variant("alpha");

        store.Anchors.Should().Be(4, "beta aged alpha out; the default is never aged out");
    }

    [Fact]
    public void A_name_no_variant_serves_is_composed_unmemoized()
    {
        var store = new Store();

        StorageNameGenerator.Compose(typeof(Widget), "alpha", store.GetNamingCapability(Services())).Value.Should().Be("base#alpha");
        StorageNameGenerator.Compose(typeof(Widget), "alpha", store.GetNamingCapability(Services())).Value.Should().Be("base#alpha");

        store.Anchors.Should().Be(2);
    }

    [Fact]
    public void Variants_serve_only_their_entity_store_and_source()
    {
        var variants = Variants(new Store(), source: "Default");

        variants.Serves(typeof(Widget), "SPEC", null).Should().BeTrue("the store key is case-insensitive and Default is no source");
        variants.Serves(typeof(Widget), "spec", "Default").Should().BeTrue();
        variants.Serves(typeof(Gadget), "spec", null).Should().BeFalse();
        variants.Serves(typeof(Widget), "other", null).Should().BeFalse();
        variants.Serves(typeof(Widget), "spec", "tenant_a").Should().BeFalse();
    }

    [Fact]
    public void A_routed_source_leads_every_name_it_issues()
    {
        var variants = Variants(new Store(), source: "tenant_a");

        variants.Variant("alpha").Container.Value.Should().Be("tenant_a#base#alpha");
    }

    private static StorageVariants Variants(Store store, int capacity = 8, string? source = null)
        => new(typeof(Widget), store, NameGrammar.Unbounded, source, capacity, Services());

    private static IServiceProvider Services() => new ServiceCollection().BuildServiceProvider();

    private sealed class Store : INamingProvider
    {
        private int _anchors;
        private int _capabilities;

        public string Provider => "spec";
        public int Anchors => Volatile.Read(ref _anchors);
        public int Capabilities => Volatile.Read(ref _capabilities);

        public StorageNamingCapability GetNamingCapability(IServiceProvider services)
        {
            Interlocked.Increment(ref _capabilities);
            return new StorageNamingCapability
            {
                NameOverride = _ =>
                {
                    Interlocked.Increment(ref _anchors);
                    return "base";
                }
            };
        }
    }
}
