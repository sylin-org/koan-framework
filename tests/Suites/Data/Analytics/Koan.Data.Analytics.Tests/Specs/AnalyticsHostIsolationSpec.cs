using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Analytics.Tests.Specs;

/// <summary>
/// The analytics catalog belongs to the host that composed it: questions, golden checks and the gap log declared or
/// recorded in host A are not seen in host B, side by side in one process, even when B composes inside A's flow.
/// </summary>
public sealed class AnalyticsHostIsolationSpec(SqliteFixture fixture)
{
    private Task<IntegrationHost> Start(Action declare)
        => KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "sqlite")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", fixture.ConnectionString)
            .WithSetting("Koan:Data:Analytics:RefreshLoopEnabled", "false")
            .ConfigureServices(services => services.AddKoan(declare))
            .Start();

    [Fact]
    public async Task Two_hosts_keep_their_own_questions_golden_checks_and_gaps()
    {
        await using var hostA = await Start(() =>
        {
            Analytics.Question<AnalyticsProbe, string>("iso-shared-name", q => q.Count());
            Analytics.Question<AnalyticsProbe, string>("iso-a-only", q => q.Count());
            AnalyticsGoldenQuestions.Register(new AnalyticsGoldenQuestion
            {
                QuestionName = "iso-a-only",
                Assert = _ => null
            });
        });

        // Host B composes while host A is bound in this flow: its declarations still land in B alone, and the
        // same question name is no duplicate because each host owns its own catalog.
        IntegrationHost hostB;
        using (AppHost.PushScope(hostA.Services))
        {
            hostB = await Start(() =>
            {
                Analytics.Question<AnalyticsProbe, string>("iso-shared-name", q => q.Count());
                Analytics.Question<AnalyticsProbe, string>("iso-b-only", q => q.Count());
            });
        }

        await using var _ = hostB;

        var catalogA = hostA.Services.GetRequiredService<AnalyticsCatalogRegistry>();
        var catalogB = hostB.Services.GetRequiredService<AnalyticsCatalogRegistry>();
        catalogA.Should().NotBeSameAs(catalogB);
        catalogA.Names().Should().Equal("iso-a-only", "iso-shared-name");
        catalogB.Names().Should().Equal("iso-b-only", "iso-shared-name");
        catalogA.Golden().Select(g => g.QuestionName).Should().Equal("iso-a-only");
        catalogB.Golden().Should().BeEmpty("host A's golden set never reaches host B");

        using (AppHost.PushScope(hostA.Services))
        {
            AnalyticsCatalog.Names().Should().NotContain("iso-b-only");
            FluentActions.Invoking(() => Analytics.Shape("iso-missing-in-a"))
                .Should().Throw<KeyNotFoundException>();
            AnalyticsGapLog.Recent().Select(g => g.Name).Should().Equal("iso-missing-in-a");
        }

        using (AppHost.PushScope(hostB.Services))
        {
            AnalyticsCatalog.Names().Should().NotContain("iso-a-only");
            AnalyticsGapLog.TotalCount.Should().Be(0, "a gap recorded in host A is host A's telemetry");
        }

        (await AnalyticsHarness.Audit(hostB.Services)).Should().BeEmpty("host B declared no golden checks");
    }
}
