using System.Linq;
using System.Security.Claims;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Koan.Data.Core.Relationships;
using Koan.Mcp;
using Koan.Mcp.Options;
using Koan.Mcp.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Mcp.Conformance.Tests;

/// <summary>
/// AN7 (docs/assessment/09 §5) — governed edge traversal as discovery. Relationships are already declared
/// (<c>[Parent]</c>); the projector READS them and exposes the navigable graph in the <c>koan://entities</c>
/// catalog as terse edge descriptors — so the whole graph is navigable WITHOUT any edge becoming a tool
/// (no catalog explosion). An edge is a route, never a verb. Per-grant: an edge to a WALLED target type is
/// ABSENT (walled-means-silent — the field name would otherwise leak the target's existence). The actual
/// traversal runs through the already-governed Query tool (the edge carries the recipe: target + via field).
/// </summary>
public sealed class EdgeTraversalSpec : IClassFixture<EdgeFixture>
{
    private readonly EdgeFixture _fx;

    public EdgeTraversalSpec(EdgeFixture fx) => _fx = fx;

    // The catalog as a caller holding articles:read sees it: both ends of the edges are reachable.
    private Task<JsonObject> CatalogEntity(string name)
    {
        var handler = _fx.Services.GetRequiredService<Koan.Mcp.Hosting.McpServer>().CreateHandler();
        var read = handler.ReadResourceFor(EntityCatalogResourceProvider.ResourceUri, Koan.Mcp.TestKit.McpHarnessFixtureBase.Principal("articles:read"));
        var doc = JsonNode.Parse(read.Contents.Single().Text)!.AsObject();
        return Task.FromResult(doc["entities"]!.AsArray().OfType<JsonObject>().First(e => e["name"]?.GetValue<string>() == name));
    }

    private static JsonArray Edges(JsonObject entity) => (entity["edges"] as JsonArray) ?? new JsonArray();

    [Fact]
    public async Task The_catalog_lists_child_edges_to_a_visible_target()
    {
        var author = await CatalogEntity("author");
        var childEdges = Edges(author).OfType<JsonObject>()
            .Where(e => e["kind"]?.GetValue<string>() == "child" && e["target"]?.GetValue<string>() == "article").ToList();

        childEdges.Select(e => e["via"]?.GetValue<string>())
            .Should().Contain("AuthorId").And.Contain("EditorId", "both same-target edges are navigable (no collapse)");
        childEdges.Should().OnlyContain(e => e["cardinality"]!.GetValue<string>() == "many", "a child edge is to-many");
    }

    [Fact]
    public async Task The_catalog_lists_parent_edges()
    {
        var article = await CatalogEntity("article"); // the scoped caller sees the scoped child
        var parentEdges = Edges(article).OfType<JsonObject>()
            .Where(e => e["kind"]?.GetValue<string>() == "parent" && e["target"]?.GetValue<string>() == "author").ToList();

        parentEdges.Select(e => e["via"]?.GetValue<string>())
            .Should().Contain("AuthorId").And.Contain("EditorId");
        parentEdges.Should().OnlyContain(e => e["cardinality"]!.GetValue<string>() == "one", "a parent edge is to-one");
    }

    [Fact]
    public async Task An_edge_carries_the_navigation_recipe()
    {
        var author = await CatalogEntity("author");
        var edge = Edges(author).OfType<JsonObject>()
            .First(e => e["kind"]?.GetValue<string>() == "child" && e["via"]?.GetValue<string>() == "AuthorId");

        edge["target"]?.GetValue<string>().Should().Be("article", "the recipe names the target entity tool to query");
        edge["via"]?.GetValue<string>().Should().Be("AuthorId", "the recipe names the field to filter on");
        edge["name"]?.GetValue<string>().Should().NotBeNullOrEmpty("the edge has a stable handle");
    }

    [Fact]
    public void An_edge_to_a_walled_target_is_absent_for_an_unscoped_grant()
    {
        // The REMOTE per-grant path: an anonymous caller lacks articles:read, so `article` is walled.
        var provider = new EntityCatalogResourceProvider(
            _fx.Services.GetRequiredService<McpEntityRegistry>(),
            _fx.Services.GetRequiredService<IRelationshipMetadata>(),
            _fx.Services.GetRequiredService<Koan.Web.Authorization.IAccessGateCache>(),
            _fx.Services.GetRequiredService<IServiceScopeFactory>());

        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());
        var doc = JsonNode.Parse(provider.Read(EntityCatalogResourceProvider.ResourceUri, anonymous)!.Text)!.AsObject();
        var entities = doc["entities"]!.AsArray();

        entities.OfType<JsonObject>().Select(e => e["name"]?.GetValue<string>())
            .Should().NotContain("article", "a scoped entity is walled for an unscoped caller");

        var author = entities.OfType<JsonObject>().First(e => e["name"]?.GetValue<string>() == "author");
        Edges(author).OfType<JsonObject>().Should().NotContain(e => e["target"]!.GetValue<string>() == "article",
            "an edge to a walled target is absent — the field name would otherwise leak the target's existence");
    }
}
