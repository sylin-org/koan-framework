using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Analytics.Runtime;
using Koan.Data.Analytics.Web.Controllers;
using Koan.Testing.Integration;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Koan.Testing.Shared;

namespace Koan.Data.Analytics.Tests.Specs;

/// <summary>
/// The analytics doors honor the author's bounds: a caller may only tighten the declared row cap, a bounded export
/// refuses rather than buffering the whole table, text cells a spreadsheet would execute are neutralized, and a
/// [Privileged] member cannot become a grouped dimension.
/// </summary>
public sealed class AnalyticsDoorBoundsSpec(SqliteFixture fixture) : IDisposable
{
    private readonly KoanTestFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    public sealed class PrivilegedAnalyticsProbe : Entity
    {
        public string Category { get; set; } = "";

        [Privileged]
        public string Handle { get; set; } = "";
    }

    private sealed class ProbeAnalyticsController : AnalyticsController<AnalyticsProbe, string>;

    private static ProbeAnalyticsController ControllerFor(IServiceProvider services) =>
        new()
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = services }
            }
        };

    [Fact]
    public void A_privileged_member_cannot_be_grouped_measured_or_filtered()
    {
        Action by = () => Analytics.Question<PrivilegedAnalyticsProbe, string>(
            $"bounds-by-privileged-{Guid.CreateVersion7():N}",
            q => q.By(x => x.Handle).Count());
        by.Should().Throw<NotSupportedException>().Which.Message.Should().Contain("privileged");

        Action where = () => Analytics.Question<PrivilegedAnalyticsProbe, string>(
            $"bounds-where-privileged-{Guid.CreateVersion7():N}",
            q => q.Where(x => x.Handle == "h").Count());
        where.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public async Task A_caller_row_cap_can_tighten_but_never_widen_the_declared_cap()
    {
        var tag = "bounds-cap-" + Guid.CreateVersion7().ToString("N")[..10];
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "sqlite")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", fixture.ConnectionString)
            .WithSetting("Koan:Data:Analytics:RefreshLoopEnabled", "false")
            .ConfigureServices(services => services.AddKoan(() =>
                Analytics.Question<AnalyticsProbe, string>($"{tag}-by-name",
                    q => q.Where(p => p.Name.StartsWith(tag)).By(p => p.Name).Count().CapRowsAt(2))))
            .Start();
        AppHost.Bind(host.Services);
        for (var index = 0; index < 5; index++)
            await new AnalyticsProbe { Name = $"{tag}-g{index}" }.Save();

        var controller = new AnalyticsCatalogController
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = host.Services }
            }
        };

        var widened = (AnalyticsResult)((ObjectResult)await controller.Ask($"{tag}-by-name", rowCap: int.MaxValue)).Value!;
        widened.Rows.Should().HaveCount(2, "the caller cannot raise the declared CapRowsAt bound");
        widened.Completion.Should().Be(AnalyticsCompletion.RowCapped);

        var unbounded = (AnalyticsResult)((ObjectResult)await controller.Ask($"{tag}-by-name", rowCap: -1)).Value!;
        unbounded.Rows.Should().HaveCount(2, "a non-positive cap falls back to the declared cap");

        var tightened = (AnalyticsResult)((ObjectResult)await controller.Ask($"{tag}-by-name", rowCap: 1)).Value!;
        tightened.Rows.Should().HaveCount(1, "a caller may tighten the declared cap");
    }

    [Fact]
    public async Task A_caller_row_cap_can_tighten_a_question_that_declares_none()
    {
        var tag = "bounds-nocap-" + Guid.CreateVersion7().ToString("N")[..10];
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "sqlite")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", fixture.ConnectionString)
            .WithSetting("Koan:Data:Analytics:RefreshLoopEnabled", "false")
            .ConfigureServices(services => services.AddKoan(() =>
                Analytics.Question<AnalyticsProbe, string>($"{tag}-by-name",
                    q => q.Where(p => p.Name.StartsWith(tag)).By(p => p.Name).Count())))
            .Start();
        AppHost.Bind(host.Services);
        for (var index = 0; index < 5; index++)
            await new AnalyticsProbe { Name = $"{tag}-g{index}" }.Save();

        var controller = new AnalyticsCatalogController
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = host.Services }
            }
        };

        var tightened = (AnalyticsResult)((ObjectResult)await controller.Ask($"{tag}-by-name", rowCap: 2)).Value!;
        tightened.Rows.Should().HaveCount(2, "a caller may tighten the option ceiling when the question declares no cap");
    }

    [Fact]
    public async Task The_rows_door_refuses_a_parquet_export_past_the_limit_and_neutralizes_csv_formulas()
    {
        var tag = "bounds-exp-" + Guid.CreateVersion7().ToString("N")[..10];
        var materialization = _temp.File($"koan-bounds-{Guid.CreateVersion7():N}.duckdb");
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "sqlite")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", fixture.ConnectionString)
            .WithSetting("Koan:Data:Analytics:AllowHttpRefreshTrigger", "true")
            .WithSetting("Koan:Data:Analytics:RefreshLoopEnabled", "false")
            .WithSetting("Koan:Data:Analytics:MaterializationConnectionString", $"Data Source={materialization}")
            .ConfigureServices(services => services.AddKoan(() =>
                Analytics.Question<AnalyticsProbe, string>($"{tag}-mat",
                    q => q.Where(p => p.Priority == 987654)
                          .By(p => p.Name).Count()
                          .Materialize(r => r.Every(TimeSpan.FromHours(6)).ServeWithin(TimeSpan.FromHours(6))))))
            .Start();
        AppHost.Bind(host.Services);
        await new AnalyticsProbe { Name = $"={tag}-a", Priority = 987654 }.Save();
        await new AnalyticsProbe { Name = $"{tag}-b", Priority = 987654 }.Save();
        await new AnalyticsProbe { Name = $"{tag}-c", Priority = 987654 }.Save();

        var controller = ControllerFor(host.Services);
        (await controller.Refresh($"{tag}-mat",
            host.Services.GetRequiredService<AnalyticsProjectionRefresher>(),
            host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<AnalyticsOptions>>(),
            CancellationToken.None)).Should().BeOfType<OkObjectResult>();

        var refused = await controller.Rows($"{tag}-mat", limit: 1, format: "parquet");
        refused.Should().BeOfType<BadRequestObjectResult>("three rows exceed the one-row bound the other formats honor");

        var csv = (ContentResult)await controller.Rows($"{tag}-mat", limit: 10, format: "csv");
        csv.Content.Should().Contain($"'={tag}-a").And.NotContain($"\n={tag}-a");
    }
}
