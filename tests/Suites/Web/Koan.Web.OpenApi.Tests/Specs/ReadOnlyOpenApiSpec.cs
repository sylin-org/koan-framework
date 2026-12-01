using System.Net;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Koan.Web.OpenApi.Tests;

/// <summary>
/// DATA-0183 (03b section Q, 07): OpenAPI omits write and transition operations for read-only Entities while keeping
/// read operations and keeping write operations for writable Entities; <c>/_koan/client.mjs</c> and
/// <c>/_koan/client.d.ts</c> omit write methods for read-only Entities and keep them for writable Entities.
/// </summary>
public sealed class ReadOnlyOpenApiSpec(OpenApiWebApplicationFactory factory)
    : IClassFixture<OpenApiWebApplicationFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OpenApi_and_client_surface_omit_writes_for_read_only_entities_and_keep_them_for_writable()
    {
        using var client = factory.CreateClientForEnvironment("Development");

        var openApiResp = await client.GetAsync("/openapi/v1.json", Ct);
        openApiResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var doc = JsonNode.Parse(await openApiResp.Content.ReadAsStringAsync(Ct))!.AsObject();
        var paths = doc["paths"]!.AsObject();

        // Read-only entity: read operations stay, write/bulk/transition operations are omitted.
        var roCollection = paths["/api/openapi-readonly"]!.AsObject();
        roCollection.ContainsKey("get").Should().BeTrue();
        roCollection.ContainsKey("post").Should().BeFalse();
        roCollection.ContainsKey("delete").Should().BeFalse();

        var roById = paths["/api/openapi-readonly/{id}"]!.AsObject();
        roById.ContainsKey("get").Should().BeTrue();
        roById.ContainsKey("put").Should().BeFalse();
        roById.ContainsKey("patch").Should().BeFalse();
        roById.ContainsKey("delete").Should().BeFalse();

        paths["/api/openapi-readonly/query"]!.AsObject().ContainsKey("post").Should().BeTrue("POST /query is a read");
        paths["/api/openapi-readonly/new"]!.AsObject().ContainsKey("get").Should().BeTrue("GET /new is a read");
        paths.ContainsKey("/api/openapi-readonly/bulk").Should().BeFalse();
        paths.ContainsKey("/api/openapi-readonly/all").Should().BeFalse();
        paths.ContainsKey("/api/openapi-readonly/{id}/archive").Should().BeFalse();

        // Writable entity: read, write, bulk, and transition operations are all present.
        var rwCollection = paths["/api/openapi-writable"]!.AsObject();
        rwCollection.ContainsKey("get").Should().BeTrue();
        rwCollection.ContainsKey("post").Should().BeTrue();
        rwCollection.ContainsKey("delete").Should().BeTrue();

        var rwById = paths["/api/openapi-writable/{id}"]!.AsObject();
        rwById.ContainsKey("get").Should().BeTrue();
        rwById.ContainsKey("put").Should().BeTrue();
        rwById.ContainsKey("patch").Should().BeTrue();
        rwById.ContainsKey("delete").Should().BeTrue();

        var rwBulk = paths["/api/openapi-writable/bulk"]!.AsObject();
        rwBulk.ContainsKey("post").Should().BeTrue();
        rwBulk.ContainsKey("delete").Should().BeTrue();

        paths["/api/openapi-writable/all"]!.AsObject().ContainsKey("delete").Should().BeTrue();
        paths["/api/openapi-writable/{id}/archive"]!.AsObject().ContainsKey("post").Should().BeTrue();

        // /_koan/client.mjs and /_koan/client.d.ts agree.
        var script = await client.GetStringAsync("/_koan/client.mjs", Ct);
        var dts = await client.GetStringAsync("/_koan/client.d.ts", Ct);

        var roLine = script.Split('\n').Single(static line => line.Contains("openapiReadonly: createEntityClient(", StringComparison.Ordinal));
        roLine.Should().Contain("canList: true");
        roLine.Should().Contain("canGet: true");
        roLine.Should().Contain("canQuery: true");
        roLine.Should().Contain("canWrite: false");
        roLine.Should().Contain("canPatch: false");
        roLine.Should().Contain("canDelete: false");
        roLine.Should().Contain("verbs: []");

        var rwLine = script.Split('\n').Single(static line => line.Contains("openapiWritable: createEntityClient(", StringComparison.Ordinal));
        rwLine.Should().Contain("canWrite: true");
        rwLine.Should().Contain("canPatch: true");
        rwLine.Should().Contain("canDelete: true");
        rwLine.Should().Contain("\"archive\"");

        var roDts = ExtractClientBlock(dts, "openapiReadonly");
        roDts.Should().Contain("list(");
        roDts.Should().Contain("get(");
        roDts.Should().Contain("where(");
        roDts.Should().NotContain("create(");
        roDts.Should().NotContain("update(");
        roDts.Should().NotContain("save(");
        roDts.Should().NotContain("patch(");
        roDts.Should().NotContain("remove(");
        roDts.Should().NotContain("transition(");
        roDts.Should().NotContain("transitions:");

        var rwDts = ExtractClientBlock(dts, "openapiWritable");
        rwDts.Should().Contain("create(");
        rwDts.Should().Contain("update(");
        rwDts.Should().Contain("save(");
        rwDts.Should().Contain("patch(");
        rwDts.Should().Contain("remove(");
        rwDts.Should().Contain("transition(");
        rwDts.Should().Contain("transitions:");
    }

    private static string ExtractClientBlock(string dts, string collectionName)
    {
        var marker = $"  {collectionName}: {{";
        var start = dts.IndexOf(marker, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, $"client.d.ts should contain '{collectionName}'");
        var end = dts.IndexOf("\n  };", start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start);
        return dts[start..end];
    }
}

public enum OpenApiArchiveState
{
    Active,
    Archived
}

[Storage(Name = "openapi_readonly_items", ReadOnly = true)]
public sealed class OpenApiReadOnlyItem : Entity, IConfiguredEntity
{
    public string Name { get; set; } = "";
    public OpenApiArchiveState State { get; set; } = OpenApiArchiveState.Active;

    public static void Configure() => OpenApiReadOnlyItem.Lifecycle.States(i => i.State, sm => sm
        .Initial(OpenApiArchiveState.Active)
        .On("archive", from: OpenApiArchiveState.Active, to: OpenApiArchiveState.Archived));
}

[Route("api/openapi-readonly")]
public sealed class OpenApiReadOnlyController : EntityController<OpenApiReadOnlyItem>;

[Storage(Name = "openapi_writable_items")]
public sealed class OpenApiWritableItem : Entity, IConfiguredEntity
{
    public string Name { get; set; } = "";
    public OpenApiArchiveState State { get; set; } = OpenApiArchiveState.Active;

    public static void Configure() => OpenApiWritableItem.Lifecycle.States(i => i.State, sm => sm
        .Initial(OpenApiArchiveState.Active)
        .On("archive", from: OpenApiArchiveState.Active, to: OpenApiArchiveState.Archived));
}

[Route("api/openapi-writable")]
public sealed class OpenApiWritableController : EntityController<OpenApiWritableItem>;
