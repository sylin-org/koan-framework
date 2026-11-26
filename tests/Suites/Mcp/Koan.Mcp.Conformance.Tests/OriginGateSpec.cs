using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Koan.Mcp.Options;
using Koan.Mcp.TestKit;
using Koan.Web.Endpoints;

namespace Koan.Mcp.Conformance.Tests;

/// <summary>Boots an MCP host exposing ONLY <see cref="Lockbox"/> (an <c>origin:local</c>-gated entity).</summary>
public sealed class OriginEntityFixture : McpHarnessFixtureBase
{
    protected override void ConfigureMcp(McpServerOptions options) => options.AllowedEntities.Add("lockbox");
}

/// <summary>
/// SEC-0004 origin (ARCH-0092 Phase 3.3) — the transport-trust dimension enforced end-to-end over MCP. The STDIO
/// raw handler stamps <c>origin:local</c>, so it may read a <c>[Access(read: "origin:local")]</c> entity; a remote
/// caller (the request builder defaults an un-stamped, non-HTTP principal to <c>origin:remote</c>) is denied. Code
/// mode is held to the same gate — local over STDIO, remote otherwise — so it cannot out-privilege the transport.
/// </summary>
public sealed class OriginGateSpec : IClassFixture<OriginEntityFixture>
{
    private readonly OriginEntityFixture _fx;

    public OriginGateSpec(OriginEntityFixture fx) => _fx = fx;

    private string ReadTool => _fx.ResolveToolName("lockbox", EntityEndpointOperationKind.Collection);

    [Fact]
    public async Task A_stdio_caller_is_local_and_may_read_an_origin_local_entity()
    {
        // CallToolAsync goes through the raw McpRpcHandler (the STDIO path), which stamps origin:local.
        var result = await _fx.CallToolAsync(ReadTool, new JsonObject());
        McpHarnessFixtureBase.IsShortCircuited(result).Should().BeFalse(
            "the STDIO raw handler stamps origin:local — the gate admits the read");
    }

    [Fact]
    public async Task A_remote_caller_is_denied_an_origin_local_entity()
    {
        // CallToolFor with an un-stamped principal → the request builder fails safe to origin:remote.
        var result = await _fx.CallToolAsAsync(ReadTool, new JsonObject(), McpHarnessFixtureBase.Principal(scopes: "anything"));
        McpHarnessFixtureBase.IsShortCircuited(result).Should().BeTrue(
            "a remote caller is not local — origin:local denies it (transport-trust ≠ identity)");
    }
}
