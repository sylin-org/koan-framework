using System.Net;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Mcp.Hosting;
using Koan.Mcp.TestKit;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Mcp.Conformance.Tests;

[McpEntity(Name = "read_book", Description = "A read-only catalog book", Exposure = McpExposureMode.Full)]
public sealed class ReadBook : Entity
{
    public string Title { get; set; } = "";
    public string Visibility { get; set; } = "public";

    [McpIgnore(McpFieldDirection.Output)]
    public string EditorialNote { get; set; } = "";
}

[Route("api/readbooks")]
public sealed class ReadBooksController : EntityReadController<ReadBook>;

public sealed class ReadBookAccess : EntityAccess<ReadBook>
{
    public override IAccessFilter<ReadBook> Constrain(IAccessFilter<ReadBook> q, AccessAction action)
        => action == AccessAction.Read ? q.Where(b => b.Visibility == "public") : q;
}

[McpEntity(Name = "write_note", Description = "A single-row writable note", Exposure = McpExposureMode.Full)]
public sealed class WriteNote : Entity
{
    public string Text { get; set; } = "";
}

[Route("api/writenotes")]
public sealed class WriteNotesController : EntityWriteController<WriteNote>;

[McpEntity(Name = "governed_entry", Description = "A declared entity with [Writes] and [Access]", Exposure = McpExposureMode.Full)]
public sealed class GovernedEntry : Entity
{
    public string Title { get; set; } = "";
    public string InternalNote { get; set; } = "";
}

[Route("api/governed-entries")]
[Declared]
public sealed class GovernedEntriesController : EntityController<GovernedEntry>
{
    [HttpGet("")]
    public override Task<IActionResult> GetCollection(CancellationToken ct) => base.GetCollection(ct);

    [HttpPost("")]
    [Writes(nameof(GovernedEntry.Title), Required = [nameof(GovernedEntry.Title)])]
    [Access(write: "has:scope:entries:write")]
    public override Task<IActionResult> Upsert([FromBody] GovernedEntry model, CancellationToken ct) => base.Upsert(model, ct);
}

[McpEntity(Name = "declared_tool_item", Exposure = McpExposureMode.Full)]
public sealed class DeclaredToolItem : Entity
{
    public string Label { get; set; } = "";
}

[Route("api/declared-tool-items")]
[Declared]
[Tool]
public sealed class DeclaredToolItemsController : EntityController<DeclaredToolItem>
{
    [HttpGet("")]
    [Tool(Name = "declared_tool_items_list")]
    [Access(all: Access.Anyone)]
    public override Task<IActionResult> GetCollection(CancellationToken ct) => base.GetCollection(ct);
}

internal sealed class StubEntitySemanticSearchProvider : IEntitySemanticSearchProvider
{
    public bool CanSearch(Type entityType) => entityType == typeof(ReadBook);

    public async Task<IReadOnlyList<EntitySemanticHit>> Search(
        Type entityType,
        string query,
        int topK,
        double? minScore,
        CancellationToken ct = default)
    {
        if (entityType != typeof(ReadBook)) return [];
        var all = await ReadBook.All(ct);
        var threshold = minScore ?? 0.0;
        var hits = new List<EntitySemanticHit>();
        foreach (var book in all)
        {
            var score = book.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ? 0.92 : 0.35;
            if (score >= threshold)
            {
                hits.Add(new EntitySemanticHit(book, score));
            }
        }
        return hits.OrderByDescending(h => h.Score).Take(topK).ToArray();
    }
}

public sealed class ControllerGovernanceFixture : McpHarnessFixtureBase
{
    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IEntitySemanticSearchProvider, StubEntitySemanticSearchProvider>();
        services.AddKoanControllersFrom<ReadBooksController>();
    }

    public async Task<JsonArray> ListToolsForAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        using var scope = Services.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<McpRpcDispatcher>();
        var server = scope.ServiceProvider.GetRequiredService<McpServer>();
        var response = await dispatcher.DispatchAsync(new JsonRpcEnvelope("2.0", "tools/list", null, 1), user, server.CreateHandler(), ct);
        return response?["result"]?["tools"] as JsonArray ?? new JsonArray();
    }
}

public sealed class ControllerGovernanceAndSemanticSearchSpec : IClassFixture<ControllerGovernanceFixture>
{
    private readonly ControllerGovernanceFixture _fx;

    public ControllerGovernanceAndSemanticSearchSpec(ControllerGovernanceFixture fx) => _fx = fx;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EntityReadController_exposes_only_read_tools_and_semantic_search()
    {
        var tools = await _fx.ListToolsAsync(Ct);
        var readBookTools = tools.OfType<JsonObject>()
            .Select(t => t["name"]!.GetValue<string>())
            .Where(n => n.StartsWith("read_book_", StringComparison.Ordinal))
            .ToArray();

        readBookTools.Should().BeEquivalentTo(
            "read_book_collection",
            "read_book_query",
            "read_book_new",
            "read_book_get_by_id",
            "read_book_semantic_search");

        var searchTool = tools.OfType<JsonObject>().First(t => t["name"]!.GetValue<string>() == "read_book_semantic_search");
        searchTool["annotations"]!["readOnlyHint"]!.GetValue<bool>().Should().BeTrue();
        var props = searchTool["inputSchema"]!["properties"]!.AsObject();
        props.ContainsKey("query").Should().BeTrue();
        props.ContainsKey("topK").Should().BeTrue();
        props.ContainsKey("minScore").Should().BeTrue();
    }

    [Fact]
    public async Task EntityWriteController_exposes_read_and_single_row_CRUD_without_bulk_tools()
    {
        var tools = await _fx.ListToolsAsync(Ct);
        var writeNoteTools = tools.OfType<JsonObject>()
            .Select(t => t["name"]!.GetValue<string>())
            .Where(n => n.StartsWith("write_note_", StringComparison.Ordinal))
            .ToArray();

        writeNoteTools.Should().BeEquivalentTo(
            "write_note_collection",
            "write_note_query",
            "write_note_new",
            "write_note_get_by_id",
            "write_note_upsert",
            "write_note_delete",
            "write_note_patch");
    }

    [Fact]
    public async Task Declared_controller_with_Tool_does_not_emit_unrestricted_entity_CRUD_tools()
    {
        var tools = await _fx.ListToolsAsync(Ct);
        var names = tools.OfType<JsonObject>().Select(t => t["name"]!.GetValue<string>()).ToArray();

        names.Should().Contain("declared_tool_items_list");
        names.Should().NotContain(n => n.StartsWith("declared_tool_item_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Declared_controller_enforces_Writes_allowlist_and_action_Access_gate_on_MCP()
    {
        var ungranted = McpHarnessFixtureBase.Principal();
        var ungrantedNames = (await _fx.ListToolsForAsync(ungranted, Ct))
            .OfType<JsonObject>().Select(t => t["name"]!.GetValue<string>()).ToArray();
        ungrantedNames.Should().Contain("governed_entry_collection");
        ungrantedNames.Should().NotContain("governed_entry_upsert", "overridden Upsert requires entries:write scope");

        var deniedCall = await _fx.CallToolAsAsync("governed_entry_upsert",
            new JsonObject { ["model"] = new JsonObject { ["title"] = "blocked" } },
            ungranted,
            Ct);
        McpHarnessFixtureBase.IsError(deniedCall).Should().BeTrue();

        var schema = _fx.GetToolInputSchema("governed_entry_upsert");
        var modelProps = schema["properties"]!["model"]!["properties"]!.AsObject();
        modelProps.ContainsKey("title").Should().BeTrue();
        modelProps.ContainsKey("internalNote").Should().BeFalse("[Writes] limits upsert schema to Title");

        var granted = McpHarnessFixtureBase.Principal("entries:write");
        var grantedNames = (await _fx.ListToolsForAsync(granted, Ct))
            .OfType<JsonObject>().Select(t => t["name"]!.GetValue<string>()).ToArray();
        grantedNames.Should().Contain("governed_entry_upsert");

        var disallowedFieldCall = await _fx.CallToolAsAsync("governed_entry_upsert",
            new JsonObject { ["model"] = new JsonObject { ["title"] = "ok", ["internalNote"] = "forged" } },
            granted,
            Ct);
        McpHarnessFixtureBase.IsError(disallowedFieldCall).Should().BeTrue();
        McpHarnessFixtureBase.ContentText(disallowedFieldCall).Should().Contain("internalNote");

        var allowedCall = await _fx.CallToolAsAsync("governed_entry_upsert",
            new JsonObject { ["model"] = new JsonObject { ["title"] = "valid-entry" } },
            granted,
            Ct);
        McpHarnessFixtureBase.IsError(allowedCall).Should().BeFalse(McpHarnessFixtureBase.ContentText(allowedCall));
    }

    [Fact]
    public async Task Semantic_search_enforces_EntityAccess_and_FieldAccess_across_MCP_and_Web()
    {
        await new ReadBook { Id = "rb-pub", Title = "Alpha Guide", Visibility = "public", EditorialNote = "SECRET-NOTE" }.Save(Ct);
        await new ReadBook { Id = "rb-priv", Title = "Alpha Hidden", Visibility = "private", EditorialNote = "SECRET-PRIV" }.Save(Ct);

        var mcpRes = await _fx.CallToolAsync("read_book_semantic_search",
            new JsonObject { ["query"] = "Alpha", ["topK"] = 10, ["minScore"] = 0.5 },
            Ct);
        McpHarnessFixtureBase.IsError(mcpRes).Should().BeFalse(McpHarnessFixtureBase.ContentText(mcpRes));
        var mcpText = McpHarnessFixtureBase.ContentText(mcpRes)!;
        mcpText.Should().Contain("Alpha Guide");
        mcpText.Should().NotContain("Alpha Hidden", "EntityAccess Read constraint filters out private rows");
        mcpText.Should().NotContain("SECRET-NOTE", "[McpIgnore(Output)] redacts output fields");

        var http = _fx.CreateClient();
        var webMissingQ = await http.GetAsync("/api/readbooks/search", Ct);
        webMissingQ.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var webUnsupported = await http.GetAsync("/api/writenotes/search?q=alpha", Ct);
        webUnsupported.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var webRes = await http.GetAsync("/api/readbooks/search?q=Alpha&topK=10&minScore=0.5", Ct);
        webRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var webJson = await webRes.Content.ReadAsStringAsync(Ct);
        var hits = JsonNode.Parse(webJson)!.AsArray();
        hits.Count.Should().Be(1);
        hits[0]!["item"]!["title"]!.GetValue<string>().Should().Be("Alpha Guide");
        hits[0]!["score"]!.GetValue<double>().Should().BeGreaterThan(0.5);
    }
}
