using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Mcp.Execution;
using Koan.Mcp.Hosting;
using Koan.Mcp.Resources;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Mcp.Verbs.Tests;

/// <summary>
/// DATA-0183 (03b section Q.6, 04 section 4, 07): MCP outward projection for read-only Entities — <c>tools/list</c>
/// omits mutation tools for both HTTP principals and the STDIO null principal, <c>tools/call</c> refuses them with
/// <see cref="McpErrorCodes.ReadOnly"/>, and <c>koan://entities</c> / <c>koan://self</c> omit them.
/// </summary>
public sealed class ReadOnlyMcpToolsSpec(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private const string Mara = "mara";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Tools_list_for_http_and_stdio_omits_mutation_tools_for_read_only_entity_and_keeps_them_for_writable()
    {
        var registry = forum.Services.GetRequiredService<McpEntityRegistry>();
        var roRegistration = registry.Registrations.Single(static r => r.EntityType == typeof(ReadOnlyMcpNote));
        var rwRegistration = registry.Registrations.Single(static r => r.EntityType == typeof(WritableMcpNote));
        var roReadNames = roRegistration.Tools.Where(static t => !t.IsMutation).Select(static t => t.Name).ToArray();
        var roWriteNames = roRegistration.Tools.Where(static t => t.IsMutation).Select(static t => t.Name).ToArray();
        var rwWriteNames = rwRegistration.Tools.Where(static t => t.IsMutation).Select(static t => t.Name).ToArray();

        roReadNames.Should().NotBeEmpty();
        roWriteNames.Should().NotBeEmpty();
        rwWriteNames.Should().NotBeEmpty();

        // HTTP principal tools/list
        var httpNames = (await forum.Tools(Mara))
            .Select(static t => t["name"]!.GetValue<string>())
            .ToArray();
        httpNames.Should().Contain(roReadNames);
        httpNames.Should().NotContain(roWriteNames);
        httpNames.Should().Contain(rwWriteNames);

        // STDIO tools/list (McpRpcHandler.ListTools)
        using var scope = forum.Services.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<McpServer>().CreateHandler();
        var stdioNames = (await handler.ListTools(Ct)).Tools.Select(static t => t.Name).ToArray();
        stdioNames.Should().Contain(roReadNames);
        stdioNames.Should().NotContain(roWriteNames);
        stdioNames.Should().Contain(rwWriteNames);

        // Null-principal projection (STDIO resource/visibility path where _user is null)
        var catalogProvider = forum.Services.GetServices<IMcpResourceProvider>()
            .OfType<EntityCatalogResourceProvider>()
            .Single();
        var stdioCatalog = catalogProvider.Read(EntityCatalogResourceProvider.ResourceUri, user: null);
        stdioCatalog.Should().NotBeNull();
        var stdioCatalogDoc = JsonNode.Parse(stdioCatalog!.Text)!.AsObject();
        var roStdioEntity = stdioCatalogDoc["entities"]!.AsArray()
            .Select(static e => e!.AsObject())
            .Single(e => e["name"]?.GetValue<string>() == roRegistration.DisplayName);
        var roStdioVerbs = roStdioEntity["verbs"]!.AsArray().Select(static v => v!["name"]!.GetValue<string>()).ToArray();
        roStdioVerbs.Should().Contain(roReadNames);
        roStdioVerbs.Should().NotContain(roWriteNames);
    }

    [Fact]
    public async Task Direct_tools_call_of_read_only_mutation_tool_returns_read_only_error()
    {
        var registry = forum.Services.GetRequiredService<McpEntityRegistry>();
        var roRegistration = registry.Registrations.Single(static r => r.EntityType == typeof(ReadOnlyMcpNote));
        var upsertTool = roRegistration.Tools.First(static t => t.IsMutation);

        // HTTP tools/call
        var httpResult = await forum.Call(upsertTool.Name, new JsonObject { ["id"] = "note-1", ["title"] = "Blocked" }, Mara);
        httpResult["isError"]?.GetValue<bool>().Should().BeTrue();
        httpResult["_meta"]?["errorCode"]?.GetValue<string>().Should().Be(McpErrorCodes.ReadOnly);
        httpResult["content"]?[0]?["text"]?.GetValue<string>().Should().Contain(nameof(ReadOnlyMcpNote));

        // Direct executor with null principal (STDIO)
        var executor = forum.Services.GetRequiredService<EndpointToolExecutor>();
        var stdioResult = await executor.Execute(upsertTool.Name, new JsonObject { ["id"] = "note-1", ["title"] = "Blocked" }, Ct, user: null);
        stdioResult.Success.Should().BeFalse();
        stdioResult.ErrorCode.Should().Be(McpErrorCodes.ReadOnly);
        stdioResult.ErrorMessage.Should().Contain(nameof(ReadOnlyMcpNote));
    }

    [Fact]
    public async Task Catalog_and_self_resources_omit_mutation_verbs_for_read_only_entity_over_http_and_stdio()
    {
        var registry = forum.Services.GetRequiredService<McpEntityRegistry>();
        var roRegistration = registry.Registrations.Single(static r => r.EntityType == typeof(ReadOnlyMcpNote));
        var rwRegistration = registry.Registrations.Single(static r => r.EntityType == typeof(WritableMcpNote));

        var httpCatalogReply = await forum.Rpc("resources/read", new JsonObject { ["uri"] = EntityCatalogResourceProvider.ResourceUri }, Mara);
        var httpCatalogText = httpCatalogReply["contents"]![0]!["text"]!.GetValue<string>();
        var httpCatalogDoc = JsonNode.Parse(httpCatalogText)!.AsObject();
        var roHttpEntry = httpCatalogDoc["entities"]!.AsArray()
            .Select(static e => e!.AsObject())
            .Single(e => e["name"]?.GetValue<string>() == roRegistration.DisplayName);
        roHttpEntry["verbs"]!.AsArray()
            .Select(static v => v!["isMutation"]!.GetValue<bool>())
            .Should().AllBeEquivalentTo(false);

        var rwHttpEntry = httpCatalogDoc["entities"]!.AsArray()
            .Select(static e => e!.AsObject())
            .Single(e => e["name"]?.GetValue<string>() == rwRegistration.DisplayName);
        rwHttpEntry["verbs"]!.AsArray()
            .Any(static v => v!["isMutation"]!.GetValue<bool>())
            .Should().BeTrue();

        var selfProvider = forum.Services.GetServices<IMcpResourceProvider>()
            .OfType<SelfResourceProvider>()
            .Single();
        var stdioSelf = selfProvider.Read(SelfResourceProvider.ResourceUri, user: null);
        stdioSelf.Should().NotBeNull();
        var stdioSelfDoc = JsonNode.Parse(stdioSelf!.Text)!.AsObject();
        var roSelfEntry = stdioSelfDoc["entities"]!.AsArray()
            .Select(static e => e!.AsObject())
            .Single(e => e["name"]?.GetValue<string>() == roRegistration.DisplayName);
        roSelfEntry["verbs"]!.AsArray()
            .Select(static v => v!["isMutation"]!.GetValue<bool>())
            .Should().AllBeEquivalentTo(false);
        stdioSelfDoc["prose"]!.GetValue<string>()
            .Should().Contain($"For {roRegistration.DisplayName} you can read records.");
    }
}

[Mcp(Name = "ro_mcp_note", Description = "Read-only MCP note")]
[Storage(Name = "ro_mcp_notes", ReadOnly = true)]
public sealed class ReadOnlyMcpNote : Entity
{
    public string Title { get; set; } = "";
}

[Route("api/ro-mcp-notes")]
public sealed class ReadOnlyMcpNotesController : EntityController<ReadOnlyMcpNote>;

[Mcp(Name = "rw_mcp_note", Description = "Writable MCP note")]
[Storage(Name = "rw_mcp_notes")]
public sealed class WritableMcpNote : Entity
{
    public string Title { get; set; } = "";
}

[Route("api/rw-mcp-notes")]
public sealed class WritableMcpNotesController : EntityController<WritableMcpNote>;
