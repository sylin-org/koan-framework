using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Web.Admin.Contracts;
using Koan.Web.Admin.Initialization;
using Xunit;

namespace Koan.Web.Admin.Tests;

/// <summary>
/// The Studio "Capabilities &amp; Needs" catalog: GET {studio}/studio/capabilities projects the embedded
/// docs/reference/outcomes.json against the module identities this host composed, behind the same Development gate
/// and authorization filter as studio/context.
/// </summary>
public sealed class KoanStudioCapabilitiesSpec
{
    private const string CapabilitiesRoute = "/_koan/studio/capabilities";
    private const string CatalogResourceName = "Koan.Web.Admin.outcomes.json";
    private const string AdminModuleIdentity = "Sylin.Koan.Web.Admin";
    private const string PackagePrefix = "Sylin.";
    private const int MinimumRecipeCount = 30;

    // Its required ingredients are Sylin.Koan.Data.Core and Sylin.Koan.Web; the test host composes both
    // (Koan.Web through Koan.Web.Admin, Koan.Data.Core through the InMemory connector).
    private const string FullyComposedRecipe = "model-workflows-and-states";
    private static readonly string[] FullyComposedRecipePackages = ["Sylin.Koan.Data.Core", "Sylin.Koan.Web"];

    private static readonly string[] Statuses =
    [
        KoanStudioCapabilityStatus.Active,
        KoanStudioCapabilityStatus.Partial,
        KoanStudioCapabilityStatus.Available
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Development_projects_composed_modules_and_every_embedded_recipe_with_a_status()
    {
        await using var host = await AdminWebHost.StartAsync();
        Authenticate(host.Client);

        var response = await host.Client.GetAsync(CapabilitiesRoute, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl.Should().NotBeNull();
        response.Headers.CacheControl!.NoStore.Should().BeTrue();

        var json = await response.Content.ReadAsStringAsync(Ct);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        root.GetProperty("catalogAvailable").GetBoolean().Should().BeTrue();

        var activeModules = root.GetProperty("activeModules").EnumerateArray()
            .Select(static item => item.GetString() ?? "")
            .ToArray();
        activeModules.Should().Contain(name => SameIdentity(name, AdminModuleIdentity));

        var recipes = root.GetProperty("recipes").EnumerateArray().ToArray();
        var catalogRecipeCount = EmbeddedCatalogRecipeCount();
        catalogRecipeCount.Should().BeGreaterThanOrEqualTo(MinimumRecipeCount);
        recipes.Should().HaveCount(catalogRecipeCount);
        root.GetProperty("intents").GetArrayLength().Should().BeGreaterThan(0);

        foreach (var recipe in recipes)
        {
            var id = recipe.GetProperty("id").GetString();
            recipe.GetProperty("status").GetString().Should().BeOneOf(Statuses, $"recipe '{id}' reports a known status");
            recipe.GetProperty("agentPrompt").GetString().Should()
                .Be($"Add {recipe.GetProperty("title").GetString()} to this application: follow docs/recipes/{id}.md.");

            var packages = recipe.GetProperty("packages").EnumerateArray().ToArray();
            if (packages.Length > 0 && packages.All(static package => package.GetProperty("active").GetBoolean()))
            {
                recipe.GetProperty("status").GetString().Should().Be(KoanStudioCapabilityStatus.Active);
                recipe.GetProperty("install").GetArrayLength().Should().Be(0);
            }
        }
    }

    [Fact]
    public async Task A_recipe_whose_required_packages_the_host_composed_is_active_with_nothing_to_install()
    {
        await using var host = await AdminWebHost.StartAsync();
        Authenticate(host.Client);

        var json = await host.Client.GetStringAsync(CapabilitiesRoute, Ct);
        using var document = JsonDocument.Parse(json);

        var recipe = document.RootElement.GetProperty("recipes").EnumerateArray()
            .Single(static item => item.GetProperty("id").GetString() == FullyComposedRecipe);

        var packages = recipe.GetProperty("packages").EnumerateArray()
            .ToDictionary(
                static item => item.GetProperty("id").GetString() ?? "",
                static item => item.GetProperty("active").GetBoolean(),
                StringComparer.OrdinalIgnoreCase);
        foreach (var required in FullyComposedRecipePackages)
        {
            packages.Should().ContainKey(required);
            packages[required].Should().BeTrue($"the test host composes {required}");
        }

        recipe.GetProperty("status").GetString().Should().Be(KoanStudioCapabilityStatus.Active);
        recipe.GetProperty("install").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Capabilities_projection_never_carries_configuration_values_or_secrets()
    {
        await using var host = await AdminWebHost.StartAsync();
        Authenticate(host.Client);

        var json = await host.Client.GetStringAsync(CapabilitiesRoute, Ct);

        json.Should().NotContainEquivalentOf("ConnectionString");
        json.Should().NotContainEquivalentOf("password");
        json.Should().NotContain("never-project-this");
    }

    [Theory]
    [InlineData("Production", null)]
    [InlineData("Development", "false")]
    public async Task Capabilities_are_not_discoverable_outside_development_or_when_the_studio_is_disabled(
        string environment,
        string? studioEnabled)
    {
        var settings = new Dictionary<string, string?>();
        if (studioEnabled is not null) settings["Koan:Admin:StudioEnabled"] = studioEnabled;

        await using var host = await AdminWebHost.StartAsync(environment, settings);
        Authenticate(host.Client);

        var capabilities = await host.Client.GetAsync(CapabilitiesRoute, Ct);
        var context = await host.Client.GetAsync("/_koan/studio/context", Ct);

        capabilities.StatusCode.Should().Be(HttpStatusCode.NotFound);
        context.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Capabilities_require_the_admin_policy_like_studio_context()
    {
        await using var host = await AdminWebHost.StartAsync(
            settings: new Dictionary<string, string?>
            {
                ["Koan:Admin:Authorization:AutoCreateDevelopmentPolicy"] = "false"
            },
            configureAuthorization: options => options.AddPolicy("KoanAdmin", policy => policy.RequireRole("admin")));

        var anonymous = await host.Client.GetAsync(CapabilitiesRoute, Ct);
        Authenticate(host.Client);
        var forbidden = await host.Client.GetAsync(CapabilitiesRoute, Ct);

        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Studio_html_serves_the_capabilities_and_needs_tab_with_a_search_landmark()
    {
        await using var host = await AdminWebHost.StartAsync();
        Authenticate(host.Client);

        var html = await host.Client.GetStringAsync("/_koan", Ct);
        var js = await host.Client.GetStringAsync("/_koan/studio/studio.js", Ct);
        var contextJson = await host.Client.GetStringAsync("/_koan/studio/context", Ct);

        html.Should().Contain("id=\"tab-capabilities\"");
        html.Should().Contain("Capabilities &amp; Needs");
        html.Should().Contain("<search");
        html.Should().Contain("aria-labelledby=\"tab-capabilities\"");
        js.Should().Contain("studio/capabilities");

        using var context = JsonDocument.Parse(contextJson);
        context.RootElement.GetProperty("endpoints").GetProperty("capabilitiesUrl").GetString()
            .Should().Be(CapabilitiesRoute);
    }

    private static int EmbeddedCatalogRecipeCount()
    {
        using var stream = typeof(AdminModule).Assembly.GetManifestResourceStream(CatalogResourceName);
        stream.Should().NotBeNull(
            "docs/reference/outcomes.json must be generated (dotnet run --project tools/Koan.Packaging -- outcomes --output docs/reference/outcomes.json) and embedded");
        using var catalog = JsonDocument.Parse(stream!);
        return catalog.RootElement.GetProperty("recipes").GetArrayLength();
    }

    private static bool SameIdentity(string left, string right)
        => string.Equals(StripPrefix(left), StripPrefix(right), StringComparison.OrdinalIgnoreCase);

    private static string StripPrefix(string identity)
        => identity.StartsWith(PackagePrefix, StringComparison.OrdinalIgnoreCase) ? identity[PackagePrefix.Length..] : identity;

    private static void Authenticate(HttpClient client)
        => client.DefaultRequestHeaders.TryAddWithoutValidation("X-Test-User", "developer");
}
