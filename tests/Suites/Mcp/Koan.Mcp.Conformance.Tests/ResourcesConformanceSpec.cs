using System.Linq;
using System.Security.Claims;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Koan.Mcp;
using Koan.Mcp.Options;
using Koan.Mcp.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Mcp.Conformance.Tests;

/// <summary>
/// P1.2 (docs/assessment/09 §O6) — MCP introspection resources. The server exposes <c>resources/list</c>
/// and <c>resources/read</c>; the framework ships the built-in <c>koan://entities</c> catalog (the
/// entities + verbs the caller may use), projected per grant. These specs go through the real RPC handler
/// (the STDIO-equivalent, local-trust path) via the harness.
/// </summary>
public sealed class ResourcesConformanceSpec : IClassFixture<ConformanceFixture>
{
    private readonly ConformanceFixture _fx;

    public ResourcesConformanceSpec(ConformanceFixture fx) => _fx = fx;

    [Fact]
    public async Task Resources_list_includes_the_entity_catalog()
    {
        var resources = await _fx.ListResourcesAsync();
        var uris = resources.OfType<JsonObject>().Select(r => r["uri"]?.GetValue<string>()).ToList();

        uris.Should().Contain(EntityCatalogResourceProvider.ResourceUri,
            "the framework ships the koan://entities introspection resource");
        var catalog = resources.OfType<JsonObject>().First(r => r["uri"]?.GetValue<string>() == EntityCatalogResourceProvider.ResourceUri);
        catalog["mimeType"]?.GetValue<string>().Should().Be("application/json");
        catalog["name"]?.GetValue<string>().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Reading_the_catalog_returns_the_projected_entities_and_verbs()
    {
        var contents = await _fx.ReadResourceAsync(EntityCatalogResourceProvider.ResourceUri);
        contents.Should().NotBeNull("koan://entities is readable");
        contents!["uri"]?.GetValue<string>().Should().Be(EntityCatalogResourceProvider.ResourceUri);
        contents["mimeType"]?.GetValue<string>().Should().Be("application/json");

        var doc = JsonNode.Parse(contents["text"]!.GetValue<string>())!.AsObject();
        var entities = doc["entities"]!.AsArray();
        var gadget = entities.OfType<JsonObject>().FirstOrDefault(e => e["name"]?.GetValue<string>() == "gadget");
        gadget.Should().NotBeNull("the gadget entity is exposed over MCP and appears in the catalog");

        var verbs = gadget!["verbs"]!.AsArray();
        verbs.OfType<JsonObject>().Select(v => v["operation"]?.GetValue<string>())
            .Should().Contain("GetById", "the catalog lists the entity's verbs");

        // SEC-0017: the raw handler projects for the STDIO principal (anonymous, origin:local), the one its calls run
        // as, so a scope-gated entity it could not call is absent.
        entities.OfType<JsonObject>().Select(e => e["name"]?.GetValue<string>())
            .Should().NotContain("vault", "an anonymous local caller cannot reach a scope-gated entity");
    }

    [Fact]
    public async Task Reading_an_unknown_uri_returns_no_contents()
    {
        var contents = await _fx.ReadResourceAsync("koan://does-not-exist");
        contents.Should().BeNull("an unknown (or unreadable) uri returns no contents — existence is not revealed");
    }

    [Fact]
    public void Catalog_projects_per_grant_for_a_concrete_remote_principal()
    {
        // A concrete (non-null) principal is the REMOTE path: it is projected per grant, NOT local-trust.
        // An anonymous remote caller sees the public entity but never the scoped one (walled-means-silent).
        var provider = new EntityCatalogResourceProvider(
            _fx.Services.GetRequiredService<McpEntityRegistry>(),
            _fx.Services.GetRequiredService<Koan.Data.Core.Relationships.IRelationshipMetadata>(),
            _fx.Services.GetRequiredService<Koan.Web.Authorization.IAccessGateCache>(),
            _fx.Services.GetRequiredService<IServiceScopeFactory>());

        var anonymousRemote = new ClaimsPrincipal(new ClaimsIdentity());
        var doc = JsonNode.Parse(provider.Read(EntityCatalogResourceProvider.ResourceUri, anonymousRemote)!.Text)!.AsObject();
        var names = doc["entities"]!.AsArray().OfType<JsonObject>().Select(e => e["name"]?.GetValue<string>()).ToList();

        names.Should().Contain("gadget", "a public entity is visible to an anonymous remote caller");
        names.Should().NotContain("vault", "a scoped entity is omitted for an unscoped remote caller (walled-means-silent)");
    }
}
