using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Modules;
using Koan.Core.Scope;
using Koan.Core.Semantics.Contributions;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Analytics.Runtime;
using Koan.Data.Analytics.Web.Controllers;
using Koan.Data.Core.Axes;
using Koan.Testing.Integration;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Koan.Testing.Shared;

namespace Koan.Data.Analytics.Tests.Specs;

public sealed class AnalyticsP0AndSingleGenericSpec(SqliteFixture fixture) : IAsyncDisposable
{
    private readonly KoanTestFolder _temp = new();
    private IntegrationHost? _host;

    public async ValueTask DisposeAsync()
    {
        if (_host is not null) await _host.DisposeAsync();
        _temp.Dispose();
    }

    public sealed class IntKeyProbe : Entity<int>
    {
        public string Tag { get; set; } = "";
        public decimal Amount { get; set; }
    }

    public sealed class ContainerScopedProbe : Entity
    {
        public string Name { get; set; } = "";
        public decimal Score { get; set; }
    }

    public sealed class RequiredScopedProbe : Entity
    {
        public string Name { get; set; } = "";
    }

    private sealed class SingleGenericController : AnalyticsController<AnalyticsProbe>;

    private async Task<IServiceProvider> Boot(string tag, Action declare)
    {
        var materialization = _temp.File($"koan-p0-{tag}.duckdb");
        if (File.Exists(materialization)) File.Delete(materialization);

        var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "sqlite")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", fixture.ConnectionString)
            .WithSetting("Koan:Data:Analytics:MaterializationConnectionString", $"Data Source={materialization}")
            .WithSetting("Koan:Data:Analytics:RefreshLoopEnabled", "false")
            .ConfigureServices(services => services.AddKoan(declare))
            .Start();
        _host = host;
        AppHost.Bind(host.Services);
        return host.Services;
    }

    private static string Tag() => Guid.CreateVersion7().ToString("N")[..12];

    [Fact]
    public async Task Ask_time_parameter_overrides_bypass_fresh_materialization_without_backfilling_and_explain_compute()
    {
        var tag = Tag();
        var name = $"p0-10a-{tag}";
        var services = await Boot(tag, () =>
        {
            Analytics.Question<AnalyticsProbe>(name, q => q
                .WithParameterDefault<int>("min-priority", 0)
                .Where(p => p.Name.StartsWith(tag) && p.Priority >= Analytics.P<int>("min-priority"))
                .By(p => p.Name)
                .Sum(p => p.Score)
                .Materialize(m => m.ServeWithin(TimeSpan.FromHours(6)).BackfillOnRead()));
        });
        await new AnalyticsProbe { Name = $"{tag}-low", Priority = 1, Score = 10m }.Save();
        await new AnalyticsProbe { Name = $"{tag}-high", Priority = 5, Score = 50m }.Save();

        var refresher = services.GetRequiredService<AnalyticsProjectionRefresher>();
        var receipt = await refresher.Refresh(name);
        receipt.RowCount.Should().Be(2);

        var sink = services.GetRequiredService<IAnalyticsProjectionSink>();
        var initialState = await sink.ReadState(name, CancellationToken.None);
        initialState.Should().NotBeNull();

        // Matching the declared default serves the fresh materialization.
        var defaultAnswer = await Analytics.Of<AnalyticsProbe>().Run(
            name, new Dictionary<string, object?> { ["min-priority"] = 0 }, CancellationToken.None);
        defaultAnswer.ServedFrom.Should().Be("materialization");
        defaultAnswer.Rows.Should().HaveCount(2);

        // Passing an ask-time override bypasses the shared materialization and computes live.
        var overrideAnswer = await Analytics.Of<AnalyticsProbe>().Run(
            name, new Dictionary<string, object?> { ["min-priority"] = 5 }, CancellationToken.None);
        overrideAnswer.ServedFrom.Should().Be("live");
        overrideAnswer.Age.Should().Be("live");
        overrideAnswer.Engine.Should().Be("sqlite");
        overrideAnswer.Rows.Should().ContainSingle();
        overrideAnswer.Rows[0].Values["Name"].Should().Be($"{tag}-high");
        Convert.ToDecimal(overrideAnswer.Rows[0].Values["sum_Score"]).Should().Be(50m);

        // The shared default materialization was not corrupted or backfilled.
        var afterState = await sink.ReadState(name, CancellationToken.None);
        afterState!.LastRefreshUtc.Should().Be(initialState!.LastRefreshUtc);
        afterState.RowCount.Should().Be(2);
        var storedRows = await sink.ReadRows(name, 10, 0, null, CancellationToken.None);
        storedRows.Should().HaveCount(2);

        // Explain agrees 100% with Run.
        var overrideExplain = await Analytics.Explain(name, new Dictionary<string, object?> { ["min-priority"] = 5 });
        overrideExplain.Would.Should().Be("compute");
        overrideExplain.Engine.Should().Be("sqlite");
        overrideExplain.Reason.Should().Be("ask-time parameters override the shared materialization, so the answer is computed live");

        var defaultExplain = await Analytics.Explain(name, new Dictionary<string, object?> { ["min-priority"] = 0 });
        defaultExplain.Would.Should().Be("serve");
        defaultExplain.Engine.Should().Be("duckdb");
    }

    [Fact]
    public async Task Ambient_partition_bypasses_shared_projection_in_run_explain_and_doors()
    {
        var tag = Tag();
        var name = $"p0-10b-part-{tag}";
        Koan.Data.Analytics.Recipes.AnalyticsQuestion<AnalyticsProbe> question = null!;
        var services = await Boot(tag, () =>
        {
            question = Analytics.Question<AnalyticsProbe>(name, q => q
                .Where(p => p.Name.StartsWith(tag))
                .By(p => p.Name)
                .Sum(p => p.Score)
                .Materialize(m => m.ServeWithin(TimeSpan.FromHours(6))));
        });
        await new AnalyticsProbe { Name = $"{tag}-default", Score = 15m }.Save();
        using (EntityContext.Partition("archive"))
        {
            await new AnalyticsProbe { Name = $"{tag}-archive", Score = 99m }.Save();
        }

        await question.Refresh(services, CancellationToken.None);

        (await Analytics.Of<AnalyticsProbe>().Run(name, ct: CancellationToken.None))
            .ServedFrom.Should().Be("materialization");
        (await Analytics.Explain(name)).Would.Should().Be("serve");

        using (EntityContext.Partition("archive"))
        {
            var partitionedRun = await Analytics.Of<AnalyticsProbe>().Run(name, ct: CancellationToken.None);
            partitionedRun.ServedFrom.Should().Be("live");
            partitionedRun.Engine.Should().Be("sqlite");
            partitionedRun.Rows.Should().ContainSingle();
            partitionedRun.Rows[0].Values["Name"].Should().Be($"{tag}-archive");
            Convert.ToDecimal(partitionedRun.Rows[0].Values["sum_Score"]).Should().Be(99m);

            var partitionedExplain = await Analytics.Explain(name);
            partitionedExplain.Would.Should().Be("compute");
            partitionedExplain.Engine.Should().Be("sqlite");

            await FluentActions.Awaiting(() => Analytics.Rows(name))
                .Should().ThrowAsync<NotSupportedException>();
            await FluentActions.Awaiting(() => Analytics.Facets(name, "Name"))
                .Should().ThrowAsync<NotSupportedException>();
            await FluentActions.Awaiting(() => Analytics.History(name))
                .Should().ThrowAsync<NotSupportedException>();
            await FluentActions.Awaiting(() => question.Refresh(services, CancellationToken.None))
                .Should().ThrowAsync<NotSupportedException>();
        }
    }

    [Fact]
    public async Task Container_scope_plan_bypasses_shared_projection_in_run_explain_and_doors()
    {
        var tag = Tag();
        var name = $"p0-10b-scope-{tag}";
        Koan.Data.Analytics.Recipes.AnalyticsQuestion<ContainerScopedProbe> question = null!;
        var services = await Boot(tag, () =>
        {
            question = Analytics.Question<ContainerScopedProbe>(name, q => q
                .Where(p => p.Name.StartsWith(tag))
                .By(p => p.Name)
                .Sum(p => p.Score)
                .Materialize(m => m.ServeWithin(TimeSpan.FromHours(6))));
        });
        await new ContainerScopedProbe { Name = $"{tag}-host", Score = 12m }.Save();
        using (ContainerScopeAmbient.Use("blue"))
        {
            await new ContainerScopedProbe { Name = $"{tag}-blue", Score = 88m }.Save();
        }

        // Unscoped caller refreshes and serves the shared projection.
        await question.Refresh(services, CancellationToken.None);
        (await Analytics.Of<ContainerScopedProbe>().Run(name, ct: CancellationToken.None))
            .ServedFrom.Should().Be("materialization");
        (await Analytics.Explain(name)).Would.Should().Be("serve");

        // Multi-grade Container ScopePlan active without any read filter or partition.
        using (ContainerScopeAmbient.Use("blue"))
        {
            var scopedRun = await Analytics.Of<ContainerScopedProbe>().Run(name, ct: CancellationToken.None);
            scopedRun.ServedFrom.Should().Be("live");
            scopedRun.Engine.Should().Be("sqlite");
            scopedRun.Rows.Should().ContainSingle();
            scopedRun.Rows[0].Values["Name"].Should().Be($"{tag}-blue");
            Convert.ToDecimal(scopedRun.Rows[0].Values["sum_Score"]).Should().Be(88m);

            var scopedExplain = await Analytics.Explain(name);
            scopedExplain.Would.Should().Be("compute");
            scopedExplain.Engine.Should().Be("sqlite");

            await FluentActions.Awaiting(() => Analytics.Rows(name))
                .Should().ThrowAsync<NotSupportedException>();
            await FluentActions.Awaiting(() => question.Refresh(services, CancellationToken.None))
                .Should().ThrowAsync<NotSupportedException>();
        }

        // Missing required dimension triggers ScopeRequiredException -> IsProjectionIsolated() == true.
        var requiredDiagnostics = services.GetRequiredService<IDataService>()
            .GetScopeDiagnostics<RequiredScopedProbe, string>();
        requiredDiagnostics.IsProjectionIsolated().Should().BeTrue();
    }

    [Fact]
    public async Task Single_generic_surface_questions_interoperate_and_resolve_non_string_keys()
    {
        var tag = Tag();
        var q1 = $"single-q1-{tag}";
        var q2 = $"single-q2-{tag}";
        var qInt = $"single-int-{tag}";

        var services = await Boot(tag, () =>
        {
            Analytics.Question<AnalyticsProbe>(q1, q => q
                .Where(p => p.Name.StartsWith(tag))
                .Sum(p => p.Score));
            Analytics.Question<AnalyticsProbe, string>(q2, q => q
                .Where(p => p.Name.StartsWith(tag))
                .Count());
            Analytics.Question<IntKeyProbe>(qInt, q => q
                .Where(p => p.Tag == tag)
                .Sum(p => p.Amount));
        });
        await new AnalyticsProbe { Name = $"{tag}-a", Score = 15m }.Save();
        await new AnalyticsProbe { Name = $"{tag}-b", Score = 25m }.Save();
        await new IntKeyProbe { Id = 101, Tag = tag, Amount = 42m }.Save();
        await new IntKeyProbe { Id = 102, Tag = tag, Amount = 8m }.Save();

        // Single-generic Run & Ask on Entity (string key).
        var r1 = await Analytics.Of<AnalyticsProbe>().Run(q1, ct: CancellationToken.None);
        Convert.ToDecimal(r1.Rows.Single().Values["sum_Score"]).Should().Be(40m);

        var ephemeral = await Analytics.Of<AnalyticsProbe>().Ask(
            q => q.Where(p => p.Name.StartsWith(tag)).Count(), CancellationToken.None);
        Convert.ToInt64(ephemeral.Rows.Single().Values["count"]).Should().Be(2);

        // Interoperability across single-generic and two-generic surfaces.
        var cross1 = await Analytics.Of<AnalyticsProbe, string>().Run(q1, ct: CancellationToken.None);
        Convert.ToDecimal(cross1.Rows.Single().Values["sum_Score"]).Should().Be(40m);

        var cross2 = await Analytics.Of<AnalyticsProbe>().Run(q2, ct: CancellationToken.None);
        Convert.ToInt64(cross2.Rows.Single().Values["count"]).Should().Be(2);

        // Non-string key entity (Entity<int>) without specifying TKey.
        var intRun = await Analytics.Of<IntKeyProbe>().Run(qInt, ct: CancellationToken.None);
        Convert.ToDecimal(intRun.Rows.Single().Values["sum_Amount"]).Should().Be(50m);

        var intAsk = await Analytics.Of<IntKeyProbe>().Ask(
            q => q.Where(p => p.Tag == tag).Count(), CancellationToken.None);
        Convert.ToInt64(intAsk.Rows.Single().Values["count"]).Should().Be(2);

        // Single-generic AnalyticsController<TEntity>.
        var controller = new SingleGenericController
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = services }
            }
        };
        var recipesJson = System.Text.Json.JsonSerializer.Serialize(((ObjectResult)await controller.Recipes()).Value!);
        recipesJson.Should().Contain(q1).And.Contain(q2);

        var controllerResult = (AnalyticsResult)((ObjectResult)await controller.Results(q1, n: 10)).Value!;
        Convert.ToDecimal(controllerResult.Rows.Single().Values["sum_Score"]).Should().Be(40m);
    }
}

public sealed class AnalyticsTestScopeModule : KoanModule, IContributeTo<ScopeContributionTarget>
{
    public void Contribute(ScopeContributionTarget target)
    {
        target.Optional(
            "analytics-test-env",
            static () => ContainerScopeAmbient.Current is { Length: > 0 } v
                ? ScopeValue.For(v)
                : ScopeValue.Missing,
            static type => type == typeof(AnalyticsP0AndSingleGenericSpec.ContainerScopedProbe),
            IsolationGrade.Container);

        target.Require(
            "analytics-test-required",
            static () => ScopeValue.Missing,
            static type => type == typeof(AnalyticsP0AndSingleGenericSpec.RequiredScopedProbe),
            "Required scope missing in test.",
            IsolationGrade.Container);
    }
}

internal static class ContainerScopeAmbient
{
    private static readonly AsyncLocal<string?> State = new();

    public static string? Current => State.Value;

    public static IDisposable Use(string value)
    {
        var previous = State.Value;
        State.Value = value;
        return new Reset(previous);
    }

    private sealed class Reset(string? previous) : IDisposable
    {
        public void Dispose() => State.Value = previous;
    }
}
