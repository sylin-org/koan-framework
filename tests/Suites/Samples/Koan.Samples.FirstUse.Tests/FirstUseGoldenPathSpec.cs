using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core.Diagnostics;
using Koan.FirstUse.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Samples.FirstUse.Tests;

public sealed class FirstUseGoldenPathSpec(FirstUseFixture fixture) : IClassFixture<FirstUseFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Fresh_host_persists_enforces_version_etag_explains_facts_and_exposes_governed_mcp_tools()
    {
        using var client = fixture.CreateClient();

        // 1. POST /api/approvals creates an Approval with ETag; GET /api/approvals lists it.
        var created = await client.PostAsJsonAsync(
            "/api/approvals",
            new { subject = "Approve supplier invoice" },
            Ct);
        created.StatusCode.Should().Be(HttpStatusCode.OK);
        var initialETag = created.Headers.ETag?.Tag;
        initialETag.Should().Be("\"1\"");

        var createdBody = await ReadJson(created);
        var approvalId = createdBody.RootElement.GetProperty("id").GetString();
        approvalId.Should().NotBeNullOrWhiteSpace();
        createdBody.RootElement.GetProperty("subject").GetString().Should().Be("Approve supplier invoice");
        createdBody.RootElement.GetProperty("state").GetString().Should().Be(nameof(ApprovalState.Pending));

        var listResponse = await client.GetAsync("/api/approvals", Ct);
        listResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var listBody = await ReadJson(listResponse);
        listBody.RootElement.EnumerateArray()
            .Select(item => item.GetProperty("id").GetString())
            .Should().Contain(approvalId);

        // 2. Updating with matching If-Match advances version; stale If-Match returns 412 Precondition Failed.
        using (var validUpdate = new HttpRequestMessage(HttpMethod.Put, $"/api/approvals/{approvalId}")
        {
            Content = JsonContent.Create(new
            {
                id = approvalId,
                subject = "Approve supplier invoice",
                state = nameof(ApprovalState.Approved)
            })
        })
        {
            validUpdate.Headers.TryAddWithoutValidation("If-Match", initialETag!);
            var updated = await client.SendAsync(validUpdate, Ct);
            updated.StatusCode.Should().Be(HttpStatusCode.OK);
            updated.Headers.ETag?.Tag.Should().Be("\"2\"");
        }

        using (var staleUpdate = new HttpRequestMessage(HttpMethod.Put, $"/api/approvals/{approvalId}")
        {
            Content = JsonContent.Create(new
            {
                id = approvalId,
                subject = "Stale write",
                state = nameof(ApprovalState.Rejected)
            })
        })
        {
            staleUpdate.Headers.TryAddWithoutValidation("If-Match", initialETag!);
            var staleResponse = await client.SendAsync(staleUpdate, Ct);
            staleResponse.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        }

        // 3. /.well-known/Koan/facts returns 200 OK without CollectionFailed.
        var factsResponse = await client.GetAsync("/.well-known/Koan/facts", Ct);
        factsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await factsResponse.Content.ReadAsStringAsync(Ct)).Should().NotContain("CollectionFailed");

        var snapshot = fixture.Services.GetRequiredService<IKoanRuntimeFacts>().Current;
        snapshot.Complete.Should().BeTrue();
        snapshot.Facts.Should().Contain(fact =>
            fact.Code == "koan.data.adapter.selected"
            && fact.Summary.Contains("sqlite", StringComparison.OrdinalIgnoreCase));
        snapshot.Facts.Should().NotContain(fact => fact.State == KoanFactState.CollectionFailed);

        // 4. Governed MCP tool discovery lists approval tools and hides local-only remove from remote callers.
        using var mcpRequest = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""",
                Encoding.UTF8,
                "application/json")
        };
        mcpRequest.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("application/json"));
        mcpRequest.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("text/event-stream"));

        var mcpResponse = await client.SendAsync(mcpRequest, Ct);
        mcpResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var mcpBody = await ReadJson(mcpResponse);
        var toolNames = mcpBody.RootElement
            .GetProperty("result")
            .GetProperty("tools")
            .EnumerateArray()
            .Select(tool => tool.GetProperty("name").GetString()!)
            .ToArray();

        toolNames.Should().Contain(name => name.StartsWith("approval_", StringComparison.Ordinal));
        toolNames.Should().Contain("approval_collection");
        toolNames.Should().Contain("approval_upsert");
        toolNames.Should().NotContain("approval_delete");
    }

    private static async Task<JsonDocument> ReadJson(HttpResponseMessage response)
        => await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
}
