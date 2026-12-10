using System.Security.Claims;
using Koan.Core;
using Koan.Core.Hosting.App;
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
/// SEC-0043: an analytics door reaches an Entity's data only through the entity gate's admission for the real caller and
/// the right action, so the caller's own answer (refusal, absence from the catalog, a scope on the live answer) is the
/// Entity's, not a copy of its ladder.
/// </summary>
public sealed class AnalyticsAdmissionSpec(SqliteFixture fixture) : IDisposable
{
    private readonly KoanTestFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    public sealed class AdmittedRow : Entity
    {
        public string Owner { get; set; } = "";
        public string Tag { get; set; } = "";
        public decimal Amount { get; set; }
    }

    // Reads are open; only an update is bounded to the caller's own rows.
    public sealed class AdmittedRowAccess : EntityAccess<AdmittedRow>
    {
        public override IAccessFilter<AdmittedRow> Constrain(IAccessFilter<AdmittedRow> filter, AccessAction action)
        {
            if (action == AccessAction.Update && !Principal.IsInRole("admin"))
            {
                var name = Principal.Identity?.Name ?? string.Empty;
                return filter.Where(row => row.Owner == name);
            }
            return filter;
        }
    }

    private sealed class AdmittedController : AnalyticsController<AdmittedRow, string>;

    private sealed class BlockProvider : IAuthorizationProvider
    {
        public int Order => 10;

        public Task<AuthorizeDecision?> Evaluate(AuthorizeRequest request, CancellationToken ct = default)
        {
            if (request.Resource is Type entityType && entityType == typeof(AdmittedRow))
                return Task.FromResult<AuthorizeDecision?>(request.Subject.IsInRole("blocked")
                    ? AuthorizeDecision.Forbidden("blocked")
                    : AuthorizeDecision.Allowed());
            return Task.FromResult<AuthorizeDecision?>(null);
        }
    }

    private static ClaimsPrincipal Caller(string name, params string[] roles)
    {
        var claims = new List<Claim> { new(ClaimTypes.Name, name) };
        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    private static TController For<TController>(TController controller, IServiceProvider services, ClaimsPrincipal user)
        where TController : ControllerBase
    {
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { RequestServices = services, User = user }
        };
        return controller;
    }

    private async Task<(IntegrationHost Host, string Recipe)> Start()
    {
        var tag = "adm-" + Guid.CreateVersion7().ToString("N")[..10];
        var recipe = $"sec-{tag}-mat";
        var materialization = _temp.File($"koan-adm-{Guid.CreateVersion7():N}.duckdb");
        var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "sqlite")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", fixture.ConnectionString)
            .WithSetting("Koan:Data:Analytics:AllowHttpRefreshTrigger", "true")
            .WithSetting("Koan:Data:Analytics:RefreshLoopEnabled", "false")
            .WithSetting("Koan:Data:Analytics:MaterializationConnectionString", $"Data Source={materialization}")
            .ConfigureServices(services =>
            {
                services.AddKoan(() =>
                    Analytics.Question<AdmittedRow, string>(recipe,
                        q => q.Where(r => r.Tag == tag).By(r => r.Owner).Sum(r => r.Amount)
                              .Materialize(m => m.ServeWithin(TimeSpan.FromHours(1)))));
                services.AddScoped<EntityAccess<AdmittedRow>, AdmittedRowAccess>();
                services.AddSingleton<IAuthorizationProvider, BlockProvider>();
            })
            .Start();
        AppHost.Bind(host.Services);
        await new AdmittedRow { Owner = "alice", Tag = tag, Amount = 5m }.Save();
        return (host, recipe);
    }

    [Fact]
    public async Task A_caller_the_entity_refuses_finds_the_question_absent_from_the_catalog_and_refused_on_every_read_door()
    {
        var (host, recipe) = await Start();
        await using var _ = host;
        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;

        var blocked = For(new AnalyticsCatalogController(), services, Caller("mallory", "blocked"));
        var listed = System.Text.Json.JsonSerializer.Serialize(((OkObjectResult)await blocked.Catalog(TestContext.Current.CancellationToken)).Value!);
        listed.Should().NotContain(recipe);
        ((ObjectResult)await blocked.Shape(recipe, TestContext.Current.CancellationToken)).StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        var recipes = For(new AdmittedController(), services, Caller("mallory", "blocked"));
        ((ObjectResult)await recipes.Recipes(TestContext.Current.CancellationToken)).StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        ((ObjectResult)await recipes.Shape(recipe, TestContext.Current.CancellationToken)).StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task A_caller_the_entity_admits_finds_the_question_in_the_catalog_and_its_shape()
    {
        var (host, recipe) = await Start();
        await using var _ = host;
        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;

        var alice = For(new AnalyticsCatalogController(), services, Caller("alice"));
        var listed = System.Text.Json.JsonSerializer.Serialize(((OkObjectResult)await alice.Catalog(TestContext.Current.CancellationToken)).Value!);
        listed.Should().Contain(recipe);
        (await alice.Shape(recipe, TestContext.Current.CancellationToken)).Should().BeOfType<OkObjectResult>();
    }

    [Fact]
    public async Task A_refresh_is_refused_to_a_caller_whose_writes_the_entity_bounds_and_runs_for_one_it_does_not()
    {
        var (host, recipe) = await Start();
        await using var _ = host;
        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;
        var refresher = services.GetRequiredService<AnalyticsProjectionRefresher>();
        var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<AnalyticsOptions>>();
        var ct = TestContext.Current.CancellationToken;

        var alice = For(new AdmittedController(), services, Caller("alice"));
        (await alice.Refresh(recipe, refresher, options, ct)).Should().BeOfType<BadRequestObjectResult>();

        var admin = For(new AdmittedController(), services, Caller("root", "admin"));
        (await admin.Refresh(recipe, refresher, options, ct)).Should().BeOfType<OkObjectResult>();
    }
}
