using System.Security.Claims;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Analytics.Runtime;
using Koan.Data.Analytics.Web.Controllers;
using Koan.Testing.Integration;
using Koan.Web.Authorization;
using Koan.Web.Hooks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Koan.Testing.Shared;

namespace Koan.Data.Analytics.Tests.Specs;

/// <summary>
/// SEC-0042 Seam 2: enforces <see cref="EntityAuthorization"/> and row-level <see cref="EntityAccess{TEntity}"/>
/// isolation across <see cref="AnalyticsController{TEntity}"/>, <see cref="AnalyticsCatalogController"/>, and
/// <see cref="AnalyticsAskOptions.Filter"/>, bypassing shared materialized projections whenever a caller scope applies.
/// </summary>
public sealed class AnalyticsEntityAccessParitySpec(SqliteFixture fixture) : IDisposable
{
    private readonly KoanTestFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    public sealed class ScopedAnalyticsRow : Entity
    {
        public string Owner { get; set; } = "";
        public string Tag { get; set; } = "";
        public decimal Amount { get; set; }
    }

    public sealed class ScopedAnalyticsRowAccess : EntityAccess<ScopedAnalyticsRow>
    {
        public override IAccessFilter<ScopedAnalyticsRow> Constrain(IAccessFilter<ScopedAnalyticsRow> filter, AccessAction action)
        {
            if (action == AccessAction.Read && !Principal.IsInRole("admin"))
            {
                var name = Principal.Identity?.Name ?? string.Empty;
                return filter.Where(row => row.Owner == name);
            }
            return filter;
        }
    }

    private sealed class ScopedAnalyticsController : AnalyticsController<ScopedAnalyticsRow, string>;

    private sealed class RoleGateAuthorizeProvider : IAuthorizationProvider
    {
        public int Order => 10;

        public Task<AuthorizeDecision?> Evaluate(AuthorizeRequest request, CancellationToken ct = default)
        {
            if (request.Resource is Type entityType && entityType == typeof(ScopedAnalyticsRow))
            {
                if (request.Subject.IsInRole("blocked"))
                    return Task.FromResult<AuthorizeDecision?>(AuthorizeDecision.Forbidden("blocked"));
                return Task.FromResult<AuthorizeDecision?>(AuthorizeDecision.Allowed());
            }
            return Task.FromResult<AuthorizeDecision?>(null);
        }
    }

    private static ClaimsPrincipal Principal(string name, params string[] roles)
    {
        var claims = new List<Claim> { new(ClaimTypes.Name, name) };
        foreach (var role in roles)
            claims.Add(new Claim(ClaimTypes.Role, role));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    private static TController AttachContext<TController>(
        TController controller,
        IServiceProvider services,
        ClaimsPrincipal user)
        where TController : ControllerBase
    {
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                RequestServices = services,
                User = user
            }
        };
        return controller;
    }

    [Fact]
    public async Task AnalyticsAskOptions_Filter_scopes_live_execution_and_bypasses_materialization()
    {
        var tag = "askfilter-" + Guid.CreateVersion7().ToString("N")[..10];
        Koan.Data.Analytics.Recipes.AnalyticsQuestion<ScopedAnalyticsRow, string> question = null!;

        var materialization = _temp.File($"koan-sec-anl-{Guid.CreateVersion7():N}.duckdb");
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "sqlite")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", fixture.ConnectionString)
            .WithSetting("Koan:Data:Analytics:RefreshLoopEnabled", "false")
            .WithSetting("Koan:Data:Analytics:MaterializationConnectionString", $"Data Source={materialization}")
            .ConfigureServices(services => services.AddKoan(() =>
                question = Analytics.Question<ScopedAnalyticsRow, string>($"sec-{tag}-sum",
                    q => q.Where(r => r.Tag == tag).By(r => r.Owner).Sum(r => r.Amount)
                          .Materialize(m => m.ServeWithin(TimeSpan.FromHours(1))))))
            .Start();
        AppHost.Bind(host.Services);

        await new ScopedAnalyticsRow { Owner = "alice", Tag = tag, Amount = 10m }.Save();
        await new ScopedAnalyticsRow { Owner = "alice", Tag = tag, Amount = 20m }.Save();
        await new ScopedAnalyticsRow { Owner = "bob", Tag = tag, Amount = 100m }.Save();

        await question.Refresh(host.Services, CancellationToken.None);

        // Unscoped ask serves from materialization with both owners.
        var unscoped = await question.Execute(host.Services, 100, null, null, CancellationToken.None);
        unscoped.ServedFrom.Should().Be("materialization");
        unscoped.Rows.Should().HaveCount(2);

        // Scoped ask bypasses materialization and computes live only over alice's rows.
        var scoped = await question.Execute(
            host.Services,
            100,
            null,
            new AnalyticsAskOptions { Filter = Filter.Eq(nameof(ScopedAnalyticsRow.Owner), "alice") },
            CancellationToken.None);

        scoped.ServedFrom.Should().Be("live");
        scoped.Rows.Should().ContainSingle();
        scoped.Rows[0].Values["Owner"].Should().Be("alice");
        Convert.ToDecimal(scoped.Rows[0].Values["sum_Amount"]).Should().Be(30m);
    }

    [Fact]
    public async Task AnalyticsController_and_CatalogController_enforce_EntityAccess_and_refuse_projections_when_scoped()
    {
        var tag = "ctlsec-" + Guid.CreateVersion7().ToString("N")[..10];
        var recipe = $"sec-{tag}-mat";
        Koan.Data.Analytics.Recipes.AnalyticsQuestion<ScopedAnalyticsRow, string> question = null!;

        var materialization = _temp.File($"koan-ctl-sec-{Guid.CreateVersion7():N}.duckdb");
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "sqlite")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", fixture.ConnectionString)
            .WithSetting("Koan:Data:Analytics:AllowHttpRefreshTrigger", "true")
            .WithSetting("Koan:Data:Analytics:RefreshLoopEnabled", "false")
            .WithSetting("Koan:Data:Analytics:MaterializationConnectionString", $"Data Source={materialization}")
            .ConfigureServices(services =>
            {
                services.AddKoan(() =>
                    question = Analytics.Question<ScopedAnalyticsRow, string>(recipe,
                        q => q.Where(r => r.Tag == tag).By(r => r.Owner).Sum(r => r.Amount)
                              .Materialize(m => m.ServeWithin(TimeSpan.FromHours(1)))));
                services.AddScoped<EntityAccess<ScopedAnalyticsRow>, ScopedAnalyticsRowAccess>();
                services.AddSingleton<IAuthorizationProvider, RoleGateAuthorizeProvider>();
            })
            .Start();
        AppHost.Bind(host.Services);

        await new ScopedAnalyticsRow { Owner = "alice", Tag = tag, Amount = 15m }.Save();
        await new ScopedAnalyticsRow { Owner = "bob", Tag = tag, Amount = 85m }.Save();
        await question.Refresh(host.Services, CancellationToken.None);

        using var scope = host.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var refresher = sp.GetRequiredService<AnalyticsProjectionRefresher>();
        var opts = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AnalyticsOptions>>();

        // 1. Blocked user is denied across both controllers, and Catalog excludes denied entity recipes.
        var blockedCtl = AttachContext(new ScopedAnalyticsController(), sp, Principal("mallory", "blocked"));
        var deniedResults = (ObjectResult)await blockedCtl.Results(recipe);
        deniedResults.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        var blockedCatalog = AttachContext(new AnalyticsCatalogController(), sp, Principal("mallory", "blocked"));
        var catalogPayload = System.Text.Json.JsonSerializer.Serialize(((OkObjectResult)await blockedCatalog.Catalog()).Value!);
        catalogPayload.Should().NotContain(recipe);
        ((ObjectResult)await blockedCatalog.Ask(recipe)).StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // 2. Scoped non-admin user ("alice") sees only alice's rows live and is refused on projection-only doors.
        var aliceCtl = AttachContext(new ScopedAnalyticsController(), sp, Principal("alice"));
        var aliceResult = (AnalyticsResult)((OkObjectResult)await aliceCtl.Results(recipe)).Value!;
        aliceResult.ServedFrom.Should().Be("live");
        aliceResult.Rows.Should().ContainSingle();
        aliceResult.Rows[0].Values["Owner"].Should().Be("alice");
        Convert.ToDecimal(aliceResult.Rows[0].Values["sum_Amount"]).Should().Be(15m);

        var aliceExplain = (AnalyticsExplanation)((OkObjectResult)await aliceCtl.Explain(recipe)).Value!;
        aliceExplain.Would.Should().Be("compute");

        (await aliceCtl.Rows(recipe)).Should().BeOfType<BadRequestObjectResult>();
        (await aliceCtl.Facets(recipe, "Owner")).Should().BeOfType<BadRequestObjectResult>();
        (await aliceCtl.Delta(recipe)).Should().BeOfType<BadRequestObjectResult>();
        (await aliceCtl.History(recipe)).Should().BeOfType<BadRequestObjectResult>();
        (await aliceCtl.Refresh(recipe, refresher, opts, CancellationToken.None)).Should().BeOfType<BadRequestObjectResult>();

        var aliceCatalog = AttachContext(new AnalyticsCatalogController(), sp, Principal("alice"));
        var catalogAsk = (AnalyticsResult)((OkObjectResult)await aliceCatalog.Ask(recipe)).Value!;
        catalogAsk.ServedFrom.Should().Be("live");
        catalogAsk.Rows.Should().ContainSingle();
        catalogAsk.Rows[0].Values["Owner"].Should().Be("alice");
        (await aliceCatalog.Facets(recipe, "Owner")).Should().BeOfType<BadRequestObjectResult>();
        (await aliceCatalog.Delta(recipe)).Should().BeOfType<BadRequestObjectResult>();
        (await aliceCatalog.History(recipe)).Should().BeOfType<BadRequestObjectResult>();

        // 3. Admin user has no row scope filter -> serves from materialization and can access Rows.
        var adminCtl = AttachContext(new ScopedAnalyticsController(), sp, Principal("admin", "admin"));
        var adminResult = (AnalyticsResult)((OkObjectResult)await adminCtl.Results(recipe)).Value!;
        adminResult.ServedFrom.Should().Be("materialization");
        adminResult.Rows.Should().HaveCount(2);
        (await adminCtl.Rows(recipe)).Should().BeOfType<OkObjectResult>();
    }
}
