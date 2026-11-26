using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Koan.Mcp.Options;
using Koan.Mcp.TestKit;
using Koan.Web.Endpoints;
using Koan.Web.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Mcp.Conformance.Tests;

/// <summary>Boots <see cref="Leaf"/> under configured bounds: at most 5 per page, at most 8 unpaged.</summary>
public sealed class PagingFixture : McpHarnessFixtureBase
{
    public const int Rows = 12;

    protected override void ConfigureMcp(McpServerOptions options) => options.AllowedEntities.Add("leaf");

    protected override void ConfigureServices(IServiceCollection services)
        => services.Configure<PaginationSafetyBounds>(bounds =>
        {
            bounds.MaxPageSize = 5;
            bounds.AbsoluteMaxRecords = 8;
        });

    private bool _seeded;

    public async Task EnsureSeeded()
    {
        if (_seeded) return;
        _seeded = true;
        var models = new JsonArray(Enumerable.Range(1, Rows).Select(i => (JsonNode)new JsonObject { ["name"] = $"n{i:00}" }).ToArray());
        var seeded = await CallToolAsync(ResolveToolName("leaf", EntityEndpointOperationKind.UpsertMany), new JsonObject { ["models"] = models });
        if (IsError(seeded)) throw new System.InvalidOperationException(seeded.ToJsonString());
    }
}

/// <summary>
/// WEB-0076: the MCP collection honors page and pageSize, every paged MCP read is clamped to the configured bounds, and
/// an unpaged read over the safety limit is refused. Code-mode paging walks disjoint pages.
/// </summary>
public sealed class McpPagingSpec : IClassFixture<PagingFixture>
{
    private readonly PagingFixture _fx;

    public McpPagingSpec(PagingFixture fx) => _fx = fx;

    private string Tool(EntityEndpointOperationKind operation) => _fx.ResolveToolName("leaf", operation);

    private async Task<JsonNode> Call(string tool, JsonObject args)
    {
        await _fx.EnsureSeeded();
        return await _fx.CallToolAsync(tool, args);
    }

    private static string[] Names(JsonNode call)
        => JsonNode.Parse(McpHarnessFixtureBase.ContentText(call)!)!.AsArray().Select(row => row!["name"]!.GetValue<string>()).ToArray();

    [Fact]
    public async Task The_collection_serves_the_requested_page()
    {
        var call = await Call(Tool(EntityEndpointOperationKind.Collection),
            new JsonObject { ["page"] = 2, ["pageSize"] = 3, ["sort"] = "name" });

        McpHarnessFixtureBase.IsError(call).Should().BeFalse(call.ToJsonString());
        Names(call).Should().Equal("n04", "n05", "n06");
        call["_meta"]!["headers"]!["X-Page"]!.GetValue<string>().Should().Be("2");
    }

    [Fact]
    public async Task A_page_size_above_the_configured_maximum_is_clamped()
    {
        var collection = await Call(Tool(EntityEndpointOperationKind.Collection), new JsonObject { ["page"] = 1, ["pageSize"] = 100 });
        var query = await Call(Tool(EntityEndpointOperationKind.Query), new JsonObject { ["pageSize"] = 100000000 });

        Names(collection).Should().HaveCount(5, collection.ToJsonString());
        Names(query).Should().HaveCount(5, query.ToJsonString());
    }

    [Fact]
    public async Task An_unpaged_collection_over_the_safety_limit_is_refused()
    {
        var call = await Call(Tool(EntityEndpointOperationKind.Collection), new JsonObject());

        McpHarnessFixtureBase.IsError(call).Should().BeTrue(call.ToJsonString());
        call["_meta"]!["diagnostics"]!["shortCircuitStatusCode"]!.GetValue<int>().Should().Be(413);
    }
}
