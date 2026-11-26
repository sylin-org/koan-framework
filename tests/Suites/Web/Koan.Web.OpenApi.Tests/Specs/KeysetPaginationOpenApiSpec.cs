using System.Net;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Web.Attributes;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Koan.Web.OpenApi.Tests;

public sealed class KeysetPaginationOpenApiSpec(OpenApiWebApplicationFactory factory) : IClassFixture<OpenApiWebApplicationFactory>
{
    [Fact]
    public async Task Declared_keyset_collection_emits_after_and_size_without_offset_headers()
    {
        using var client = factory.CreateClientForEnvironment("Development");
        var resp = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var doc = JsonNode.Parse(await resp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!.AsObject();
        var getOp = doc["paths"]?["/api/keyset-probe"]?["get"]?.AsObject();
        getOp.Should().NotBeNull();

        var paramNames = getOp!["parameters"]!.AsArray()
            .Select(p => p?["name"]?.GetValue<string>())
            .Where(n => n is not null)
            .ToArray();

        paramNames.Should().Contain("after");
        paramNames.Should().Contain("size");
        paramNames.Should().NotContain(new[] { "page", "pageSize", "all" });

        var headers = getOp["responses"]?["200"]?["headers"]?.AsObject();
        if (headers is not null)
        {
            var headerNames = headers.Select(h => h.Key).ToArray();
            headerNames.Should().NotContain(new[] { "X-Total-Count", "X-Total-Pages", "X-Page" });
        }
    }
}

[StorageName("keyset_openapi_probes")]
public sealed class KeysetProbeItem : Entity
{
    public string Name { get; set; } = "";
}

[Route("api/keyset-probe")]
[Declared]
public sealed class KeysetProbeController : EntityReadController<KeysetProbeItem>
{
    [HttpGet("")]
    [Pagination(DefaultSize = 10, MaxSize = 50, DefaultSort = nameof(KeysetProbeItem.Name))]
    public override Task<IActionResult> GetCollection(CancellationToken ct) => base.GetCollection(ct);
}
