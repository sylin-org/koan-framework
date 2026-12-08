using AwesomeAssertions;
using Koan.Core.Hosting.App;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Provenance;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Core.Tests.Hosting;

/// <summary>
/// T5: startup state belongs to the host that composed it. Composing two hosts in one flow while a third is bound gives
/// each composed host its own startup timeline, boot report and provenance registry, and leaves the bound host's
/// timeline untouched.
/// </summary>
public sealed class HostStartupStateIsolationSpec
{
    [Fact]
    public void Each_composed_host_owns_its_timeline_boot_report_and_provenance()
    {
        using var bound = Build(static services => services.AddKoanCore());
        using var scope = AppHost.PushScope(bound);
        var boundTimeline = bound.GetRequiredService<KoanStartupTimelineState>();

        using var first = Build(static services => services.AddKoan());
        using var second = Build(static services => services.AddKoan());

        var firstTimeline = first.GetRequiredService<KoanStartupTimelineState>();
        var secondTimeline = second.GetRequiredService<KoanStartupTimelineState>();
        firstTimeline.Should().NotBeSameAs(secondTimeline);
        firstTimeline.MarkOf(KoanStartupStage.ComposeStarted).Should().NotBeNull();
        firstTimeline.MarkOf(KoanStartupStage.Composed).Should().NotBeNull();
        secondTimeline.MarkOf(KoanStartupStage.ComposeStarted).Should().NotBeNull();
        boundTimeline.MarkOf(KoanStartupStage.ComposeStarted).Should().BeNull(
            "composing another host never marks the host the flow already has bound");
        boundTimeline.MarkOf(KoanStartupStage.Composed).Should().BeNull();

        first.GetRequiredService<KoanBootstrapSnapshot>()
            .Should().NotBeSameAs(second.GetRequiredService<KoanBootstrapSnapshot>());
        bound.GetService<KoanBootstrapSnapshot>().Should().BeNull("a Core-only host initialized no modules");

        var firstProvenance = first.GetRequiredService<IProvenanceRegistry>();
        var secondProvenance = second.GetRequiredService<IProvenanceRegistry>();
        firstProvenance.Should().NotBeSameAs(secondProvenance);
        firstProvenance.GetOrCreateModule("core", "FirstHost.Module").Describe("1.0.0");
        secondProvenance.CurrentSnapshot.Pillars.SelectMany(static pillar => pillar.Modules)
            .Select(static module => module.Name)
            .Should().NotContain("FirstHost.Module");
    }

    [Fact]
    public void The_startup_summary_reads_the_stages_in_the_order_they_happen()
    {
        var timeline = new KoanStartupTimelineState();

        timeline.GetSummary().HasValues.Should().BeFalse();

        timeline.Mark(KoanStartupStage.ComposeStarted);
        timeline.Mark(KoanStartupStage.Composed);
        timeline.Mark(KoanStartupStage.Discovered);
        var discovered = timeline.GetSummary();
        discovered.Compose.Should().NotBeNull();
        discovered.Discover.Should().NotBeNull();
        discovered.Start.Should().BeNull("the host has not started yet");
        discovered.Total.Should().NotBeNull();

        timeline.Mark(KoanStartupStage.Started);
        var started = timeline.GetSummary();
        started.Start.Should().NotBeNull();
        started.Total.Should().BeGreaterThanOrEqualTo(started.Compose!.Value + started.Discover!.Value);
    }

    private static ServiceProvider Build(Action<IServiceCollection> compose)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        compose(services);
        return services.BuildServiceProvider();
    }
}
