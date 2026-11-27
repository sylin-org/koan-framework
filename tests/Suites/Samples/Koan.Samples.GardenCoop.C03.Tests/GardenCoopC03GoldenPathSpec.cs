using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AwesomeAssertions;
using GardenCoop.Infrastructure;
using GardenCoop.Models;
using Koan.Core.Diagnostics;
using Koan.Data.Core;
using Koan.Data.Core.Axes;
using Koan.Tenancy;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Samples.GardenCoop.C03.Tests;

public sealed class GardenCoopC03GoldenPathSpec(GardenCoopC03Fixture fixture)
    : IClassFixture<GardenCoopC03Fixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    [Fact]
    public async Task Chapter_three_isolates_coops_protects_pii_and_exposes_dev_personas()
    {
        // 1. /auth/dev is active in Development, while unauthenticated entity access is refused.
        using var anonClient = fixture.CreateClient();
        var devAuth = await anonClient.GetAsync("/auth/dev");
        devAuth.StatusCode.Should().Be(HttpStatusCode.OK);

        var anonPlots = await anonClient.GetAsync("/api/garden/plots");
        anonPlots.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // 2. Riverside steward sees only Riverside plots, produce, and reminders (preserving C01 + C02).
        using var riversideClient = await fixture.CreateAuthenticatedClientAsync("riley", GardenSeeder.RiversideTenantId);
        var riversidePlots = await riversideClient.GetFromJsonAsync<Plot[]>("/api/garden/plots", Json);
        riversidePlots!.Select(p => p.Name).Should().BeEquivalentTo(["Bed 1", "Bed 2", "Bed 3"]);

        var riversideProduce = await riversideClient.GetFromJsonAsync<Produce[]>("/api/garden/produce", Json);
        riversideProduce.Should().HaveCount(5);
        riversideProduce!.Select(p => p.Id).Should().NotContain("hilltop-sweet-corn");

        var riversideHits = await riversideClient.GetFromJsonAsync<SemanticSearchHit[]>(
            "/api/garden/produce/search?q=ripe%20red%20tomato&topK=3",
            Json);
        riversideHits.Should().NotBeNullOrEmpty();
        riversideHits![0].Item.Id.Should().Be("heirloom-tomatoes");

        // 3. Hilltop steward sees only Hilltop plots and produce; Riverside rows are strictly invisible.
        using var hilltopClient = await fixture.CreateAuthenticatedClientAsync("devon", GardenSeeder.HilltopTenantId);
        var hilltopPlots = await hilltopClient.GetFromJsonAsync<Plot[]>("/api/garden/plots", Json);
        hilltopPlots!.Select(p => p.Name).Should().BeEquivalentTo(["Terrace A", "Terrace B"]);
        hilltopPlots!.Select(p => p.Name).Should().NotContain("Bed 1");

        var hilltopProduce = await hilltopClient.GetFromJsonAsync<Produce[]>("/api/garden/produce", Json);
        hilltopProduce!.Select(p => p.Id).Should().BeEquivalentTo(["hilltop-sweet-corn", "hilltop-basil", "hilltop-strawberries"]);
        hilltopProduce!.Select(p => p.Id).Should().NotContain("heirloom-tomatoes");

        // Framework-level cross-tenant leak proof across Plot and Produce.
        await DataAxis.AssertNoLeak<Plot, string>(
            Tenant.Use,
            static () => new Plot { Name = "Probe" },
            GardenSeeder.RiversideTenantId,
            GardenSeeder.HilltopTenantId);
        await DataAxis.AssertNoLeak<Produce, string>(Tenant.Use, GardenSeeder.RiversideTenantId, GardenSeeder.HilltopTenantId);

        // MCP tools/call respects active tenant boundaries on produce_semantic_search.
        var riversideMcpSearch = await CallMcpToolAsync(riversideClient, "produce_semantic_search", new { query = "ripe red tomato", topK = 3 });
        riversideMcpSearch.Should().Contain("Heirloom Tomatoes");
        riversideMcpSearch.Should().NotContain("Hilltop Sweet Corn");

        var hilltopMcpSearch = await CallMcpToolAsync(hilltopClient, "produce_semantic_search", new { query = "golden sweet corn", topK = 3 });
        hilltopMcpSearch.Should().Contain("Hilltop Sweet Corn");
        hilltopMcpSearch.Should().NotContain("Heirloom Tomatoes");

        // 4. Member.Phone ([Pii]) round-trips decrypted via Entity and HTTP while stored encrypted in raw SQLite bytes.
        var riversideMembers = await riversideClient.GetFromJsonAsync<Member[]>("/api/garden/members", Json);
        riversideMembers!.Single(m => m.DisplayName == "Riley").Phone.Should().Be("+1-555-0101");

        using (Tenant.Use(GardenSeeder.HilltopTenantId))
        {
            var hilltopMembers = await Member.All();
            hilltopMembers.Single(m => m.DisplayName == "Devon").Phone.Should().Be("+1-555-0201");
        }

        var rawMemberPayload = ReadRawSqliteTablePayload(fixture.DatabasePath, "Member");
        rawMemberPayload.Should().Contain("kfe1:");
        rawMemberPayload.Should().NotContain("+1-555-0101");
        rawMemberPayload.Should().NotContain("+1-555-0201");

        // 5. Role-based [Access] checks: Mara (member) cannot create plots; Riley (steward) can create but cannot delete (is:admin); admin can delete.
        using var maraClient = await fixture.CreateAuthenticatedClientAsync("mara", GardenSeeder.RiversideTenantId);
        var maraCreate = await maraClient.PostAsJsonAsync("/api/garden/plots", new Plot { Name = "Unauthorized Bed" });
        maraCreate.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var rileyCreate = await riversideClient.PostAsJsonAsync("/api/garden/plots", new Plot { Name = "Disposable Role Gate Bed" });
        rileyCreate.IsSuccessStatusCode.Should().BeTrue();
        var tempPlot = await rileyCreate.Content.ReadFromJsonAsync<Plot>(Json);

        var rileyDelete = await riversideClient.DeleteAsync($"/api/garden/plots/{tempPlot!.Id}");
        rileyDelete.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var adminClient = await fixture.CreateAuthenticatedClientAsync("admin", GardenSeeder.RiversideTenantId);
        var adminDelete = await adminClient.DeleteAsync($"/api/garden/plots/{tempPlot.Id}");
        adminDelete.IsSuccessStatusCode.Should().BeTrue();

        // 6. /.well-known/Koan/facts reports Koan.Tenancy + Koan.Classification with zero CollectionFailed.
        var factsResponse = await anonClient.GetAsync("/.well-known/Koan/facts");
        factsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var factsJson = await factsResponse.Content.ReadAsStringAsync();
        factsJson.Should().Contain("Koan.Tenancy");
        factsJson.Should().Contain("Koan.Classification");
        factsJson.Should().NotContain("CollectionFailed");

        var facts = fixture.Services.GetRequiredService<IKoanRuntimeFacts>().Current;
        facts.Complete.Should().BeTrue();
        facts.Facts.Should().NotContain(fact => fact.State == KoanFactState.CollectionFailed);
    }

    private static async Task<string> CallMcpToolAsync(HttpClient client, string name, object arguments)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name, arguments } }),
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("application/json"));
        request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("text/event-stream"));

        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync();
    }

    private static string ReadRawSqliteTablePayload(string dbPath, string tableHint)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly");
        conn.Open();

        using var findTable = conn.CreateCommand();
        findTable.CommandText = """
            SELECT name FROM sqlite_master
            WHERE type='table' AND (name = $exact OR name LIKE $suffixUnderscore OR name LIKE $suffixDot)
            ORDER BY length(name) ASC
            LIMIT 1;
            """;
        findTable.Parameters.AddWithValue("$exact", tableHint);
        findTable.Parameters.AddWithValue("$suffixUnderscore", $"%_{tableHint}");
        findTable.Parameters.AddWithValue("$suffixDot", $"%.{tableHint}");
        var tableName = findTable.ExecuteScalar() as string
            ?? throw new InvalidOperationException($"Table matching '{tableHint}' not found in SQLite database.");

        using var readRows = conn.CreateCommand();
        readRows.CommandText = $"SELECT * FROM \"{tableName}\";";
        using var reader = readRows.ExecuteReader();
        var sb = new StringBuilder();
        while (reader.Read())
        {
            for (var i = 0; i < reader.FieldCount; i++)
            {
                if (!reader.IsDBNull(i))
                {
                    sb.Append(reader.GetValue(i)).Append('|');
                }
            }
        }

        return sb.ToString();
    }

    public sealed record SemanticSearchHit(Produce Item, double Score);
}
