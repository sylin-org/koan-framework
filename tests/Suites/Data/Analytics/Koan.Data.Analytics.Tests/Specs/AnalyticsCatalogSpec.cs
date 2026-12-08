using Koan.Core.Composition;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Analytics.Tests.Specs;

/// <summary>
/// The catalog is the shared vocabulary of one host: declaration is unique, listing is deterministic, and asking for
/// a question that does not exist refuses loudly — listing what IS declared — while recording the gap. A question is
/// declared while its host composes; with no host there is no catalog to declare into or read from.
/// </summary>
public sealed class AnalyticsCatalogSpec
{
    [Fact]
    public void Declared_names_are_listed_deterministically()
    {
        using var composing = KoanCompositionScope.Enter(new ServiceCollection());

        Analytics.Question<AnalyticsProbe, string>("catalog-zeta", q => q.Count());
        Analytics.Question<AnalyticsProbe, string>("catalog-alpha", q => q.Count());

        AnalyticsCatalog.Names().Should().Equal("catalog-alpha", "catalog-zeta");
    }

    [Fact]
    public void A_duplicate_name_is_a_declaration_failure_not_an_overwrite()
    {
        using var composing = KoanCompositionScope.Enter(new ServiceCollection());
        Analytics.Question<AnalyticsProbe, string>("duplicate-outside-catalog-prefix", q => q.Count());

        var duplicate = FluentActions.Invoking(() =>
            Analytics.Question<AnalyticsProbe, string>("duplicate-outside-catalog-prefix", q => q.Count()));

        duplicate.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain("already declared");
    }

    [Fact]
    public async Task An_unknown_name_refuses_with_the_catalog_and_records_the_gap()
    {
        var services = new ServiceCollection();
        using (KoanCompositionScope.Enter(services))
            Analytics.Question<AnalyticsProbe, string>("catalog-declared", q => q.Count());
        await using var provider = services.BuildServiceProvider();
        using var bound = AppHost.PushScope(provider);

        var refusal = await FluentActions.Awaiting(() => Analytics.Of<AnalyticsProbe, string>().Run("catalog-spec-no-such-question"))
            .Should().ThrowAsync<KeyNotFoundException>();

        refusal.Which.Message.Should().Contain("catalog-declared", "the refusal lists what the host declared");
        AnalyticsGapLog.TotalCount.Should().Be(1,
            "an unknown ask is a coverage signal and must be recorded, not just refused");
        AnalyticsGapLog.Recent(5).Select(g => g.Name).Should().Equal("catalog-spec-no-such-question");
    }

    [Fact]
    public void A_question_declared_with_no_host_composing_refuses_and_names_itself()
    {
        var declare = FluentActions.Invoking(() =>
            Analytics.Question<AnalyticsProbe, string>("catalog-hostless", q => q.Count()));

        declare.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain("Analytics.Question(\"catalog-hostless\")")
            .And.Contain("AddKoan");
    }

    [Fact]
    public void With_no_host_the_catalog_reads_empty_and_a_gap_records_nothing()
    {
        AppHost.Current.Should().BeNull("the spec runs in a flow with no host");

        AnalyticsCatalog.Names().Should().BeEmpty();
        AnalyticsCatalog.All().Should().BeEmpty();
        AnalyticsCatalog.Count.Should().Be(0);
        AnalyticsCatalog.TryGet("anything", out _).Should().BeFalse();

        AnalyticsGapLog.Record("hostless-gap");
        AnalyticsGapLog.TotalCount.Should().Be(0);
        AnalyticsGapLog.Recent().Should().BeEmpty();
        AnalyticsGoldenQuestions.All().Should().BeEmpty();
    }
}
