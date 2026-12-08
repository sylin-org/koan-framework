using Koan.Core.Composition;
using Koan.Data.AI;
using Koan.Data.AI.Attributes;
using Koan.Data.Core.Model;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.AI.Unit.Specs.Embedding;

/// <summary>
/// Proves that the embedding plan belongs to the composition that declared into it: idempotent per host, async types
/// read from immutable attribute metadata, and never visible to another host.
/// </summary>
/// <remarks>
/// This assembly runs Koan's generator, so its public <c>[Embedding]</c> fixtures join every host it composes; these
/// fixtures are private, outside discovery, so each composition below holds exactly what it declared.
/// </remarks>
[Trait("ADR", "AI-0021")]
[Trait("Category", "Unit")]
public sealed class EmbeddingPlanSpec
{
    [Fact]
    public void Including_an_entity_is_idempotent_per_host()
    {
        var services = new ServiceCollection();
        using (KoanCompositionScope.Enter(services))
        {
            EmbeddingPlan.Include(typeof(AsyncDocument));
            EmbeddingPlan.Include(typeof(SyncDocument));
            EmbeddingPlan.Include(typeof(AsyncDocument));
        }

        var plan = KoanCompositionScope.Find<EmbeddingPlan>(services)!;
        plan.Types.Should().Equal(typeof(AsyncDocument), typeof(SyncDocument));
        services.Count(descriptor => descriptor.ServiceType == typeof(EmbeddingPlan)).Should().Be(1);
    }

    [Fact]
    public void AsyncTypes_filters_using_immutable_attribute_metadata()
    {
        var services = new ServiceCollection();
        using (KoanCompositionScope.Enter(services))
        {
            EmbeddingPlan.Include(typeof(AsyncDocument));
            EmbeddingPlan.Include(typeof(SyncDocument));
        }

        KoanCompositionScope.Find<EmbeddingPlan>(services)!.AsyncTypes
            .Should().ContainSingle().Which.Should().Be(typeof(AsyncDocument));
    }

    [Fact]
    public void A_host_does_not_see_another_hosts_declarations()
    {
        var first = new ServiceCollection();
        var second = new ServiceCollection();
        using (KoanCompositionScope.Enter(first))
        {
            EmbeddingPlan.Include(typeof(AsyncDocument));
        }

        using (KoanCompositionScope.Enter(second))
        {
            EmbeddingPlan.Include(typeof(SyncDocument));
        }

        KoanCompositionScope.Find<EmbeddingPlan>(first)!.Types.Should().Equal(typeof(AsyncDocument));
        KoanCompositionScope.Find<EmbeddingPlan>(second)!.Types.Should().Equal(typeof(SyncDocument));
    }

    [Fact]
    public void Including_outside_a_composition_is_refused()
    {
        var include = () => EmbeddingPlan.Include(typeof(AsyncDocument));

        include.Should().Throw<InvalidOperationException>().WithMessage("*AsyncDocument embedding*");
    }

    [Fact]
    public void Including_an_entity_without_the_attribute_is_refused()
    {
        using var _ = KoanCompositionScope.Enter(new ServiceCollection());

        var include = () => EmbeddingPlan.Include(typeof(PlainDocument));

        include.Should().Throw<InvalidOperationException>().WithMessage("*declares no [Embedding]*");
    }

    [Embedding(Async = true)]
    private sealed class AsyncDocument : Entity
    {
    }

    [Embedding(Async = false)]
    private sealed class SyncDocument : Entity
    {
    }

    private sealed class PlainDocument : Entity
    {
    }
}
