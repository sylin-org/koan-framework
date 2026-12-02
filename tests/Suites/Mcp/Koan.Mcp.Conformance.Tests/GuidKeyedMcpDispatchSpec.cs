using System.Text.Json.Nodes;
using Koan.Core.Hosting.App;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Mcp.Options;
using Koan.Mcp.TestKit;
using Koan.Web.Authorization;
using Koan.Web.Endpoints;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Mcp.Conformance.Tests;

/// <summary>A value-type-keyed Entity exposed over MCP: CRUD tools plus one domain verb (ARCH-0150, v2.1 WP-S3).</summary>
[McpEntity(Name = GuidKeyedMcpDispatchSpec.EntityName)]
[Access(read: Access.Anyone, write: Access.Anyone, remove: Access.Anyone)]
public sealed class GuidGadget : Entity<Guid>
{
    public string Title { get; set; } = "";

    [Mcp("Rename the gadget.")]
    public async Task<GuidGadget> Rename(string title, CancellationToken ct = default)
    {
        Title = title;
        return await this.Save(ct);
    }
}

public sealed class GuidKeyedMcpDispatchFixture : McpHarnessFixtureBase
{
    protected override void ConfigureMcp(McpServerOptions options)
        => options.AllowedEntities.Add(GuidKeyedMcpDispatchSpec.EntityName);
}

/// <summary>
/// A <see cref="Guid"/>-keyed Entity still dispatches through the MCP paths that WP-S3 moved off
/// <c>MakeGenericMethod(entityType, keyType)</c> onto <c>EntityShape.Accept</c>: the domain-verb tool
/// (<c>EndpointToolExecutor.ExecuteDomainVerb</c>) and the JSON Patch payload (<c>RequestTranslator.BuildPatchPayload</c>).
/// JIT always has a closed generic's code, so the NativeAOT missing-code failure itself is proven by
/// <c>scripts/aot-verify.ps1</c> and the key-close ban by <see cref="McpReflectiveGenericGuardSpec"/>; these specs pin that
/// the rerouted paths keep behaving for a value-type key (a wrong key cast or a dropped dispatch fails them).
/// </summary>
public sealed class GuidKeyedMcpDispatchSpec(GuidKeyedMcpDispatchFixture fixture) : IClassFixture<GuidKeyedMcpDispatchFixture>
{
    public const string EntityName = "guid-gadget";
    private const string OriginalTitle = "gadget-original";
    private const string RenamedTitle = "gadget-renamed";
    private const string PatchedTitle = "gadget-patched";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Domain_verb_on_a_guid_keyed_entity_loads_runs_and_persists()
    {
        var prevHost = AppHost.Current;
        AppHost.Current = fixture.Services;
        try
        {
            var seeded = await new GuidGadget { Id = Guid.CreateVersion7(), Title = OriginalTitle }.Save(Ct);

            var call = await fixture.CallToolAsync(
                DomainVerbTool(nameof(GuidGadget.Rename)),
                new JsonObject { ["id"] = seeded.Id.ToString(), ["title"] = RenamedTitle },
                Ct);

            McpHarnessFixtureBase.IsError(call).Should().BeFalse("{0}", call.ToJsonString());
            McpHarnessFixtureBase.ContentText(call).Should().Contain(RenamedTitle);
            (await Data<GuidGadget, Guid>.Get(seeded.Id, Ct))!.Title.Should().Be(RenamedTitle);
        }
        finally
        {
            AppHost.Current = prevHost;
        }
    }

    [Fact]
    public async Task Domain_verb_on_a_missing_guid_key_answers_not_found_and_a_malformed_key_is_invalid()
    {
        var prevHost = AppHost.Current;
        AppHost.Current = fixture.Services;
        try
        {
            var missing = await fixture.CallToolAsync(
                DomainVerbTool(nameof(GuidGadget.Rename)),
                new JsonObject { ["id"] = Guid.CreateVersion7().ToString(), ["title"] = RenamedTitle },
                Ct);
            McpHarnessFixtureBase.IsError(missing).Should().BeTrue("{0}", missing.ToJsonString());

            var malformed = await fixture.CallToolAsync(
                DomainVerbTool(nameof(GuidGadget.Rename)),
                new JsonObject { ["id"] = "not-a-guid", ["title"] = RenamedTitle },
                Ct);
            McpHarnessFixtureBase.IsError(malformed).Should().BeTrue("{0}", malformed.ToJsonString());
        }
        finally
        {
            AppHost.Current = prevHost;
        }
    }

    [Fact]
    public async Task Json_patch_on_a_guid_keyed_entity_builds_a_typed_payload_and_persists()
    {
        var prevHost = AppHost.Current;
        AppHost.Current = fixture.Services;
        try
        {
            var seeded = await new GuidGadget { Id = Guid.CreateVersion7(), Title = OriginalTitle }.Save(Ct);

            var call = await fixture.CallToolAsync(
                fixture.ResolveToolName(EntityName, EntityEndpointOperationKind.Patch),
                new JsonObject
                {
                    ["id"] = seeded.Id.ToString(),
                    ["patch"] = new JsonArray(new JsonObject { ["op"] = "replace", ["path"] = "/title", ["value"] = PatchedTitle }),
                },
                Ct);

            McpHarnessFixtureBase.IsError(call).Should().BeFalse("{0}", call.ToJsonString());
            (await Data<GuidGadget, Guid>.Get(seeded.Id, Ct))!.Title.Should().Be(PatchedTitle);
        }
        finally
        {
            AppHost.Current = prevHost;
        }
    }

    private string DomainVerbTool(string methodName)
    {
        var registration = fixture.Services.GetRequiredService<McpEntityRegistry>().Registrations
            .Single(candidate => string.Equals(candidate.DisplayName, EntityName, StringComparison.OrdinalIgnoreCase));
        registration.KeyType.Should().Be(typeof(Guid));
        return registration.Tools.Single(tool => tool.DomainMethod?.Name == methodName).Name;
    }
}
