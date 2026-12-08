using Koan.Core;
using Koan.Core.Composition;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Core.Unit.Specs.Composition;

/// <summary>
/// A composed catalog belongs to the host that composed it (O10): declared only while that host composes, read from
/// the open composition first and the bound host second, never shared between two collections.
/// </summary>
public sealed class ComposedCatalogSpec
{
    private sealed class ProbeCatalog
    {
        private readonly List<string> _names = [];

        public IReadOnlyList<string> Names
        {
            get
            {
                lock (_names) return [.. _names];
            }
        }

        public void Add(string name)
        {
            lock (_names) _names.Add(name);
        }
    }

    private static ProbeCatalog Declare(string name)
    {
        var catalog = KoanCompositionScope.Declare("Probe.Declare", static () => new ProbeCatalog());
        catalog.Add(name);
        return catalog;
    }

    [Fact]
    public void A_hostless_declaration_throws_with_the_operation_name()
    {
        var act = () => KoanCompositionScope.Declare("Probe.Hostless", static () => new ProbeCatalog());

        act.Should().Throw<InvalidOperationException>().WithMessage("*Probe.Hostless*AddKoan*");
    }

    [Fact]
    public void A_declaration_after_the_host_is_built_throws_even_in_a_reentered_scope()
    {
        var services = new ServiceCollection();
        services.AddKoan(() => Declare("composed"));
        using var provider = services.BuildServiceProvider();

        var act = () =>
        {
            using var reentered = KoanCompositionScope.Enter(services);
            KoanCompositionScope.Declare("Probe.Late", static () => new ProbeCatalog());
        };

        act.Should().Throw<InvalidOperationException>().WithMessage("*Probe.Late*already complete*");
        provider.GetRequiredService<ProbeCatalog>().Names.Should().Equal("composed");
    }

    [Fact]
    public void Declarations_in_one_composition_reach_its_host_through_one_instance()
    {
        var services = new ServiceCollection();
        ProbeCatalog? first = null;
        ProbeCatalog? second = null;
        services.AddKoan(() =>
        {
            first = Declare("a");
            second = Declare("b");
        });

        using var provider = services.BuildServiceProvider();

        second.Should().BeSameAs(first);
        provider.GetRequiredService<ProbeCatalog>().Should().BeSameAs(first);
        provider.GetRequiredService<ProbeCatalog>().Names.Should().Equal("a", "b");
        services.Count(descriptor => descriptor.ServiceType == typeof(ProbeCatalog)).Should().Be(1);
    }

    [Fact]
    public void Two_collections_never_share_a_catalog()
    {
        var left = new ServiceCollection();
        var right = new ServiceCollection();

        ProbeCatalog fromLeft;
        ProbeCatalog fromRight;
        using (KoanCompositionScope.Enter(left)) fromLeft = Declare("left");
        using (KoanCompositionScope.Enter(right)) fromRight = Declare("right");

        fromLeft.Should().NotBeSameAs(fromRight);
        fromLeft.Names.Should().Equal("left");
        fromRight.Names.Should().Equal("right");
        KoanCompositionScope.Find<ProbeCatalog>(left).Should().BeSameAs(fromLeft);
        KoanCompositionScope.Find<ProbeCatalog>(right).Should().BeSameAs(fromRight);
    }

    [Fact]
    public void Find_reads_the_open_composition_first_and_the_bound_host_second()
    {
        var hostServices = new ServiceCollection();
        ProbeCatalog hostCatalog;
        using (KoanCompositionScope.Enter(hostServices)) hostCatalog = Declare("host");
        var provider = hostServices.BuildServiceProvider();

        KoanCompositionScope.Find<ProbeCatalog>().Should().BeNull("a flow with no host and no composition sees nothing");

        using (AppHost.PushScope(provider))
        {
            KoanCompositionScope.Find<ProbeCatalog>().Should().BeSameAs(hostCatalog);

            var composing = new ServiceCollection();
            using (KoanCompositionScope.Enter(composing))
            {
                KoanCompositionScope.Find<ProbeCatalog>().Should().BeNull(
                    "a composition open inside another host's flow reads only its own declarations");

                var own = Declare("composing");
                KoanCompositionScope.Find<ProbeCatalog>().Should().BeSameAs(own);
                own.Should().NotBeSameAs(hostCatalog);
            }

            KoanCompositionScope.Find<ProbeCatalog>().Should().BeSameAs(hostCatalog);
            hostCatalog.Names.Should().Equal("host");

            provider.Dispose();
            KoanCompositionScope.Find<ProbeCatalog>().Should().BeNull("a disposed host reads as no host");
        }
    }

    private interface IProbeView
    {
        IReadOnlyList<string> Names { get; }
    }

    private sealed class AliasedProbeCatalog : IProbeView
    {
        public List<string> Added { get; } = [];
        public IReadOnlyList<string> Names => Added;
    }

    [Fact]
    public void A_declaration_with_aliases_registers_the_one_catalog_under_each_alias()
    {
        var services = new ServiceCollection();
        services.AddKoan(() =>
        {
            KoanCompositionScope.Declare("Probe.Aliased", static () => new AliasedProbeCatalog(), typeof(IProbeView)).Added.Add("a");
            KoanCompositionScope.Declare("Probe.Aliased", static () => new AliasedProbeCatalog(), typeof(IProbeView)).Added.Add("b");
        });

        using var provider = services.BuildServiceProvider();

        var catalog = provider.GetRequiredService<AliasedProbeCatalog>();
        provider.GetServices<IProbeView>().Should().ContainSingle().Which.Should().BeSameAs(catalog);
        catalog.Names.Should().Equal("a", "b");
    }

    [Fact]
    public void An_alias_the_catalog_does_not_implement_is_refused()
    {
        using var _ = KoanCompositionScope.Enter(new ServiceCollection());

        var act = () => KoanCompositionScope.Declare("Probe.BadAlias", static () => new ProbeCatalog(), typeof(IProbeView));

        act.Should().Throw<ArgumentException>().WithMessage("*IProbeView*");
    }

    [Fact]
    public void Attach_is_idempotent_and_needs_no_open_composition()
    {
        var services = new ServiceCollection();
        var created = 0;
        ProbeCatalog Create()
        {
            created++;
            return new ProbeCatalog();
        }

        var first = KoanCompositionScope.Attach(services, Create);
        var second = KoanCompositionScope.Attach(services, Create);

        second.Should().BeSameAs(first);
        created.Should().Be(1);
        services.Count(descriptor => descriptor.ServiceType == typeof(ProbeCatalog)).Should().Be(1);

        using (KoanCompositionScope.Enter(services))
        {
            Declare("declared").Should().BeSameAs(first);
        }

        KoanCompositionScope.Find<ProbeCatalog>(services).Should().BeSameAs(first);
        first.Names.Should().Equal("declared");
    }
}
