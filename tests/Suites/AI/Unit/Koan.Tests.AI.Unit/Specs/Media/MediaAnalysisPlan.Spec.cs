using Koan.Core.Composition;
using Koan.Data.AI;
using Koan.Data.AI.Attributes;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.AI.Unit.Specs.Media;

/// <summary>
/// Proves that the media-analysis plan belongs to the composition that declared into it: idempotent per host, async
/// types read from attribute metadata, and never visible to another host.
/// </summary>
/// <remarks>The fixtures are private, outside Entity discovery, so each composition holds exactly what it declared.</remarks>
[Trait("ADR", "AI-0027")]
[Trait("Category", "Unit")]
public sealed class MediaAnalysisPlanSpec
{
    [Fact]
    public void Including_an_entity_is_idempotent_per_host()
    {
        var services = new ServiceCollection();
        using (KoanCompositionScope.Enter(services))
        {
            MediaAnalysisPlan.Include(typeof(AsyncPhoto));
            MediaAnalysisPlan.Include(typeof(SyncDocument));
            MediaAnalysisPlan.Include(typeof(AsyncPhoto));
        }

        KoanCompositionScope.Find<MediaAnalysisPlan>(services)!.Types
            .Should().Equal(typeof(AsyncPhoto), typeof(SyncDocument));
    }

    [Fact]
    public void AsyncTypes_filters_by_metadata()
    {
        var services = new ServiceCollection();
        using (KoanCompositionScope.Enter(services))
        {
            MediaAnalysisPlan.Include(typeof(AsyncPhoto));
            MediaAnalysisPlan.Include(typeof(SyncDocument));
        }

        var asyncTypes = KoanCompositionScope.Find<MediaAnalysisPlan>(services)!.AsyncTypes;
        asyncTypes.Should().Contain(typeof(AsyncPhoto), "AsyncPhoto has Async=true in attribute");
        asyncTypes.Should().NotContain(typeof(SyncDocument), "SyncDocument has Async=false in attribute");
    }

    [Fact]
    public void A_host_does_not_see_another_hosts_declarations()
    {
        var first = new ServiceCollection();
        var second = new ServiceCollection();
        using (KoanCompositionScope.Enter(first))
        {
            MediaAnalysisPlan.Include(typeof(AsyncPhoto));
        }

        using (KoanCompositionScope.Enter(second))
        {
            MediaAnalysisPlan.Include(typeof(SyncDocument));
        }

        KoanCompositionScope.Find<MediaAnalysisPlan>(first)!.Types.Should().Equal(typeof(AsyncPhoto));
        KoanCompositionScope.Find<MediaAnalysisPlan>(second)!.Types.Should().Equal(typeof(SyncDocument));
    }

    [Fact]
    public void Including_an_entity_without_the_attribute_is_refused()
    {
        using var _ = KoanCompositionScope.Enter(new ServiceCollection());

        var include = () => MediaAnalysisPlan.Include(typeof(PlainDocument));

        include.Should().Throw<InvalidOperationException>().WithMessage("*declares no [MediaAnalysis]*");
    }

    #region Test Entities

    [MediaAnalysis(Analysis = MediaAnalysis.Describe | MediaAnalysis.Ocr, Async = true)]
    private sealed class AsyncPhoto : Koan.Data.Core.Model.Entity
    {
        public string? AiDescription { get; set; }
        public string? OcrText { get; set; }
    }

    [MediaAnalysis(Analysis = MediaAnalysis.Describe, Async = false)]
    private sealed class SyncDocument : Koan.Data.Core.Model.Entity
    {
        public string? AiDescription { get; set; }
    }

    private sealed class PlainDocument : Koan.Data.Core.Model.Entity
    {
    }

    #endregion
}
