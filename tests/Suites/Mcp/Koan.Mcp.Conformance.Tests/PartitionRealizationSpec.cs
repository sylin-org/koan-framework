using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Mcp.Hosting;
using Koan.Mcp.TestKit;
using Koan.Web.Attributes;
using Koan.Web.Endpoints;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.Mcp.Conformance.Tests;

/// <summary>A row kept by a toolset that serves one partition besides its own rows.</summary>
[StorageName("an_folios")]
public sealed class Folio : Entity
{
    public string Title { get; set; } = "";
}

[Partitions("archive")]
public sealed class FolioToolset : EntityToolset<Folio>
{
    [McpTool(Name = "folio_boom", Description = "Fails the way a provider does.")]
    public string Boom() => throw new InvalidOperationException("Connection refused by db01.internal:5432 for table folio_rows");
}

/// <summary>
/// WEB-0087 and the edge of what a remote caller is told: a tool no entity controller realizes serves no partition a caller names
/// unless its toolset declares it; a failure nobody declared answers with a reference, not its message; and the STDIO JSON-RPC target
/// exposes the MCP methods only, never the handler's principal-taking methods.
/// </summary>
public sealed class PartitionRealizationSpec : IClassFixture<ToolsetFixture>
{
    private readonly ToolsetFixture _fx;

    public PartitionRealizationSpec(ToolsetFixture fx) => _fx = fx;

    [Fact]
    public async Task A_toolset_that_declares_no_partition_serves_none_a_caller_names()
    {
        var collection = _fx.ResolveToolName("sprocket", EntityEndpointOperationKind.Collection);

        McpHarnessFixtureBase.IsError(await _fx.CallTool(collection, new JsonObject())).Should().BeFalse("its own rows are served");

        var named = await _fx.CallTool(collection, new JsonObject { ["set"] = "audit" });
        McpHarnessFixtureBase.IsError(named).Should().BeTrue(named.ToJsonString());
        McpHarnessFixtureBase.ContentText(named).Should().Contain("This address serves no partition 'audit'.");
    }

    [Fact]
    public async Task A_toolset_serves_the_partitions_it_declares_and_no_other()
    {
        var collection = _fx.ResolveToolName("folio", EntityEndpointOperationKind.Collection);

        var archive = await _fx.CallTool(collection, new JsonObject { ["set"] = "archive" });
        McpHarnessFixtureBase.ContentText(archive).Should().NotContain("serves no partition", archive.ToJsonString());

        var audit = await _fx.CallTool(collection, new JsonObject { ["set"] = "audit" });
        McpHarnessFixtureBase.IsError(audit).Should().BeTrue(audit.ToJsonString());
        McpHarnessFixtureBase.ContentText(audit).Should().Contain("This address serves no partition 'audit'.");
    }

    [Fact]
    public async Task An_unexpected_failure_answers_with_a_reference_and_not_its_message()
    {
        var failed = await _fx.CallTool("folio_boom", new JsonObject());

        McpHarnessFixtureBase.IsError(failed).Should().BeTrue(failed.ToJsonString());
        var said = failed.ToJsonString();
        said.Should().NotContain("db01.internal").And.NotContain("folio_rows");
        McpHarnessFixtureBase.ContentText(failed).Should().Contain("Reference");
    }

    [Fact]
    public async Task The_stdio_target_answers_the_mcp_methods_and_not_the_handlers_principal_taking_ones()
    {
        using var scope = _fx.Services.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<McpServer>().CreateHandler();

        (await Exchange(handler, """{"jsonrpc":"2.0","id":1,"method":"ping","params":[]}"""))
            .Should().Contain("\"result\"", "an MCP method is answered");

        var named = await Exchange(handler, """{"jsonrpc":"2.0","id":2,"method":"ListResourcesFor","params":[null]}""");
        named.Should().Contain("\"error\"").And.NotContain("\"resources\"", "a method that takes the caller is no method a peer can name");
    }

    private static async Task<string> Exchange(McpRpcHandler handler, string request)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var toServer = new Pipe();
        var fromServer = new Pipe();
        var dispatcher = new StreamJsonRpcTransportDispatcher(NullLogger<StreamJsonRpcTransportDispatcher>.Instance);
        var session = dispatcher.Run(handler, toServer.Reader.AsStream(), fromServer.Writer.AsStream(), cts.Token);

        await toServer.Writer.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"), cts.Token);
        using var reader = new StreamReader(fromServer.Reader.AsStream(), Encoding.UTF8);
        var line = await reader.ReadLineAsync(cts.Token) ?? "";

        await toServer.Writer.CompleteAsync();
        await cts.CancelAsync();
        try { await session; } catch (OperationCanceledException) { }
        return line;
    }
}
