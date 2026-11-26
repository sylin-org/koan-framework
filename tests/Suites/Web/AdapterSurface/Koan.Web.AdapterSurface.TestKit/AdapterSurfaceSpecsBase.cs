using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core.Hosting.App;
using Koan.Data.Core;
using Xunit;

namespace Koan.Web.AdapterSurface.TestKit;

/// <summary>
/// Comprehensive EntityController surface specs that exercise every endpoint and every
/// sort/page scenario. Subclassed per Koan data adapter — the subclass provides the
/// <typeparamref name="TFactory"/> binding via xUnit's IClassFixture pattern.
///
/// Adapters that need infrastructure (Docker, etc.) gate via <see cref="SkippableFactAttribute"/>;
/// hosts without Docker get green-skipped tests.
/// </summary>
public abstract class AdapterSurfaceSpecsBase<TFactory> : IClassFixture<TFactory>, IAsyncLifetime
    where TFactory : class, IAdapterTestFactory
{
    protected readonly TFactory Factory;
    protected HttpClient Client => Factory.Client;
    private IDisposable? _scope;

    protected AdapterSurfaceSpecsBase(TFactory factory)
    {
        Factory = factory;
    }

    public async ValueTask InitializeAsync()
    {
        if (!Factory.IsAvailable) return;
        // Flow-scoped AppHost.Current override (Phase 1a). EntitySchemaGuard was deleted in
        // Phase 1c.1 — adapters cache their own readiness state per-instance, so there's no
        // process-wide cache to drain. AggregateConfigs.Reset() stays until Phase 1c.2.
        Koan.Data.Core.AggregateConfigs.Reset();
        _scope = AppHost.PushScope(Factory.Services);
        await Factory.ResetAsync();

        // Force explicit schema creation via the EnsureCreated instruction. Relational adapters
        // route this through the orchestrator's create path, bypassing the lazy validation gate
        // that otherwise needs DDL allowance at first-operation time. No-op for non-relational
        // adapters (they handle the instruction or throw NotSupported, both of which we swallow).
        try
        {
            await Koan.Data.Core.Data<Widget, string>.Execute<int>(
                new Koan.Data.Abstractions.Instructions.Instruction("data.ensureCreated"));
        }
        catch
        {
            // Not all adapters support EnsureCreated as an instruction; safe to ignore.
        }
    }

    public ValueTask DisposeAsync()
    {
        _scope?.Dispose();
        _scope = null;
        return ValueTask.CompletedTask;
    }

    protected void SkipIfUnavailable()
        => Assert.SkipWhen(!Factory.IsAvailable, $"[{typeof(TFactory).Name}] {Factory.UnavailableReason ?? "Adapter infrastructure unavailable"}");

    // ============================================================================================
    // GET /api/widgets — collection list
    // ============================================================================================

    [Fact]
    public async Task GetCollection_empty_returns_empty_array()
    {
        SkipIfUnavailable();

        var response = await Client.GetAsync("/api/widgets");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await ReadItems(response);
        items.Should().BeEmpty();
    }

    [Fact]
    public async Task GetCollection_after_upserts_returns_all_items()
    {
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();

        var response = await Client.GetAsync("/api/widgets");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await ReadItems(response);
        items.Should().HaveCount(3);
    }

    // === Sort grammar (DATA-0092) ===

    [Fact]
    public async Task GetCollection_sort_minus_prefix_descends()
    {
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();

        var response = await Client.GetAsync("/api/widgets?sort=-Name");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await ReadItems(response);
        items.Select(NameOf).Should().Equal("Charlie", "Bravo", "Alpha");
    }

    [Fact]
    public async Task GetCollection_sort_plus_prefix_ascends()
    {
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();

        // %2B = '+' URL-encoded. Pre-DATA-0092 this was silently dropped.
        var response = await Client.GetAsync("/api/widgets?sort=%2BName");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await ReadItems(response);
        items.Select(NameOf).Should().Equal("Alpha", "Bravo", "Charlie");
    }

    [Fact]
    public async Task GetCollection_sort_no_prefix_ascends()
    {
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();

        var response = await Client.GetAsync("/api/widgets?sort=Name");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await ReadItems(response);
        items.Select(NameOf).Should().Equal("Alpha", "Bravo", "Charlie");
    }

    [Fact]
    public async Task GetCollection_multi_field_sort_applies_in_order()
    {
        SkipIfUnavailable();
        await UpsertWidget("1", name: "Bravo", priority: 1);
        await UpsertWidget("2", name: "Alpha", priority: 3);
        await UpsertWidget("3", name: "Bravo", priority: 5);

        var response = await Client.GetAsync("/api/widgets?sort=Name,-Priority");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await ReadItems(response);
        items.Should().HaveCount(3);
        NameOf(items[0]).Should().Be("Alpha");
        NameOf(items[1]).Should().Be("Bravo");
        items[1].GetProperty("priority").GetInt32().Should().BeGreaterThan(items[2].GetProperty("priority").GetInt32());
    }

    // === The original bug: deep-path collection sort ===

    [Fact]
    public async Task GetCollection_deep_path_sort_aggregates_max_for_desc()
    {
        SkipIfUnavailable();
        await SeedWidgetsWithSightings();

        var response = await Client.GetAsync("/api/widgets?sort=-Sightings.LastChangedAt");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await ReadItems(response);
        // Expected: d (2027) > b (2026) > c (2025-06) > a (2024-06) > e (2023)
        items.Select(IdOf).Should().Equal("d", "b", "c", "a", "e");
    }

    [Fact]
    public async Task GetCollection_deep_path_sort_and_pagination_returns_correct_window()
    {
        SkipIfUnavailable();
        await SeedWidgetsWithSightings();

        var page1 = await Client.GetAsync("/api/widgets?sort=-Sightings.LastChangedAt&page=1&pageSize=2");
        page1.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadItems(page1)).Select(IdOf).Should().Equal("d", "b");

        var page2 = await Client.GetAsync("/api/widgets?sort=-Sightings.LastChangedAt&page=2&pageSize=2");
        page2.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadItems(page2)).Select(IdOf).Should().Equal("c", "a");

        var page3 = await Client.GetAsync("/api/widgets?sort=-Sightings.LastChangedAt&page=3&pageSize=2");
        page3.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadItems(page3)).Select(IdOf).Should().Equal("e");
    }

    [Fact]
    public async Task GetCollection_unresolvable_sort_field_returns_400()
    {
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();

        var response = await Client.GetAsync("/api/widgets?sort=NonexistentField");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("errors").TryGetProperty("NonexistentField", out _).Should().BeTrue();
    }

    // === Pagination + sort-after-paginate regression ===

    [Fact]
    public async Task GetCollection_page_one_sorted_asc_returns_globally_smallest_not_first_inserted()
    {
        SkipIfUnavailable();
        // Insert in reverse alpha so natural order != sorted order.
        for (var i = 9; i >= 0; i--)
        {
            await UpsertWidget($"w{i:D2}", name: $"W{(char)('A' + i)}");
        }

        var response = await Client.GetAsync("/api/widgets?sort=Name&page=1&pageSize=3");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await ReadItems(response);
        items.Should().HaveCount(3);
        items.Select(NameOf).Should().Equal("WA", "WB", "WC");
    }

    [Fact]
    public async Task GetCollection_pagination_headers_present()
    {
        SkipIfUnavailable();
        for (var i = 0; i < 10; i++)
        {
            await UpsertWidget($"w{i:D2}", name: $"W{(char)('A' + i)}");
        }

        var response = await Client.GetAsync("/api/widgets?sort=Name&page=2&pageSize=3");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("X-Page").Should().ContainSingle().Which.Should().Be("2");
        response.Headers.GetValues("X-Page-Size").Should().ContainSingle().Which.Should().Be("3");
    }

    // ============================================================================================
    // GET /api/widgets/{id}
    // ============================================================================================

    [Fact]
    public async Task GetById_returns_existing_entity()
    {
        SkipIfUnavailable();
        await UpsertWidget("the-id", name: "Hello");

        var response = await Client.GetAsync("/api/widgets/the-id");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var doc = await response.Content.ReadFromJsonAsync<JsonElement>();
        doc.GetProperty("id").GetString().Should().Be("the-id");
        doc.GetProperty("name").GetString().Should().Be("Hello");
    }

    [Fact]
    public async Task GetById_missing_returns_404()
    {
        SkipIfUnavailable();

        var response = await Client.GetAsync("/api/widgets/missing-id");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ============================================================================================
    // POST /api/widgets — upsert
    // ============================================================================================

    [Fact]
    public async Task Upsert_creates_new_entity_and_returns_it()
    {
        SkipIfUnavailable();

        var response = await Client.PostAsJsonAsync("/api/widgets", new
        {
            id = "post-1",
            name = "Created",
            priority = 7
        });
        ((int)response.StatusCode).Should().BeOneOf(200, 201);

        var got = await Client.GetAsync("/api/widgets/post-1");
        got.StatusCode.Should().Be(HttpStatusCode.OK);
        (await got.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("name").GetString().Should().Be("Created");
    }

    [Fact]
    public async Task Upsert_updates_existing_entity()
    {
        SkipIfUnavailable();
        await UpsertWidget("update-target", name: "Before");

        await Client.PostAsJsonAsync("/api/widgets", new { id = "update-target", name = "After", priority = 99 });

        var got = await Client.GetAsync("/api/widgets/update-target");
        var doc = await got.Content.ReadFromJsonAsync<JsonElement>();
        doc.GetProperty("name").GetString().Should().Be("After");
        doc.GetProperty("priority").GetInt32().Should().Be(99);
    }

    // ============================================================================================
    // POST /api/widgets/bulk — upsertMany
    // ============================================================================================

    [Fact]
    public async Task UpsertMany_creates_multiple_entities()
    {
        SkipIfUnavailable();

        var response = await Client.PostAsJsonAsync("/api/widgets/bulk", new[]
        {
            new { id = "bulk-a", name = "BulkA" },
            new { id = "bulk-b", name = "BulkB" },
            new { id = "bulk-c", name = "BulkC" }
        });
        ((int)response.StatusCode).Should().BeOneOf(200, 201);

        var list = await ReadItems(await Client.GetAsync("/api/widgets"));
        list.Select(IdOf).Should().Contain(new[] { "bulk-a", "bulk-b", "bulk-c" });
    }

    // ============================================================================================
    // DELETE /api/widgets/{id}
    // ============================================================================================

    [Fact]
    public async Task Delete_by_id_removes_entity()
    {
        SkipIfUnavailable();
        await UpsertWidget("delete-me", name: "Doomed");

        var del = await Client.DeleteAsync("/api/widgets/delete-me");
        ((int)del.StatusCode).Should().BeOneOf(200, 204);

        var got = await Client.GetAsync("/api/widgets/delete-me");
        got.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ============================================================================================
    // POST /api/widgets/query — body-query (filter + sort + page)
    // ============================================================================================

    [Fact]
    public async Task BodyQuery_with_sort_array_applies_sort()
    {
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();

        var response = await Client.PostAsJsonAsync("/api/widgets/query", new
        {
            sort = new[] { "-Name" }
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await ReadItems(response);
        items.Select(NameOf).Should().Equal("Charlie", "Bravo", "Alpha");
    }

    [Fact]
    public async Task BodyQuery_with_deep_path_sort_and_pagination()
    {
        SkipIfUnavailable();
        await SeedWidgetsWithSightings();

        var response = await Client.PostAsJsonAsync("/api/widgets/query", new
        {
            sort = new[] { "-Sightings.LastChangedAt" },
            page = 1,
            size = 2
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await ReadItems(response);
        items.Select(IdOf).Should().Equal("d", "b");
    }

    [Fact]
    public async Task BodyQuery_with_unresolvable_sort_returns_400()
    {
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();

        var response = await Client.PostAsJsonAsync("/api/widgets/query", new
        {
            sort = new[] { "DoesNotExist" }
        });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ============================================================================================
    // Sanity: full round-trip with deep-path collection (the original bug, end-to-end)
    // ============================================================================================

    [Fact]
    public async Task FullRoundTrip_deep_path_sort_pagination_matches_expected_order_for_every_page()
    {
        SkipIfUnavailable();
        await SeedWidgetsWithSightings();

        // Spot-check each page against the globally-sorted expected sequence.
        var expected = new[] { "d", "b", "c", "a", "e" };
        for (var page = 1; page <= 3; page++)
        {
            var response = await Client.GetAsync($"/api/widgets?sort=-Sightings.LastChangedAt&page={page}&pageSize=2");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var items = await ReadItems(response);
            var window = expected.Skip((page - 1) * 2).Take(2).ToArray();
            items.Select(IdOf).Should().Equal(window);
        }
    }

    // ============================================================================================
    // GET /api/widgets/new — entity template
    // ============================================================================================

    [Fact]
    public async Task GetNew_returns_empty_template()
    {
        SkipIfUnavailable();

        var response = await Client.GetAsync("/api/widgets/new");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var doc = await response.Content.ReadFromJsonAsync<JsonElement>();
        // Template should be a JSON object (not array, not null) regardless of id pre-population strategy.
        doc.ValueKind.Should().Be(JsonValueKind.Object);
    }

    // ============================================================================================
    // GET /api/widgets?filter=... — query-string filter
    // ============================================================================================

    [Fact]
    public async Task GetCollection_querystring_filter_returns_matching_subset()
    {
        Assert.SkipWhen(!Factory.SupportsQueryStringFilter, $"[{typeof(TFactory).Name}] does not support ?filter= query-string filter.");
        SkipIfUnavailable();

        await SeedAlphaBravoCharlie();

        // The controller routes ?filter=<json> into EntityCollectionRequest.FilterJson, which then
        // becomes a server-evaluated predicate. ?q= is not a filter: it is request text the framework never runs as a
        // provider query (see the ?q= specs below).
        var filter = JsonSerializer.Serialize(new { Name = "Bravo" });
        var encoded = Uri.EscapeDataString(filter);
        var response = await Client.GetAsync($"/api/widgets?filter={encoded}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var items = await ReadItems(response);
        items.Should().HaveCount(1);
        NameOf(items[0]).Should().Be("Bravo");
    }

    [Fact]
    public async Task GetCollection_querystring_filter_composes_operators_and_mixed_case_fields()
    {
        Assert.SkipWhen(!Factory.SupportsQueryStringFilter, $"[{typeof(TFactory).Name}] does not support ?filter= query-string filter.");
        SkipIfUnavailable();

        await UpsertWidget("id1", name: "Alpha", priority: 1);
        await UpsertWidget("id2", name: "Bravo", priority: 2);
        await UpsertWidget("id3", name: "Charlie", priority: 3);
        await UpsertWidget("id4", name: "Delta", priority: 4);

        var filter = "{\"$or\":[{\"pRiOrItY\":{\"$gte\":3}},{\"name\":\"Alpha\"}]}";
        var encoded = Uri.EscapeDataString(filter);
        var response = await Client.GetAsync($"/api/widgets?filter={encoded}&sort=Priority");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var items = await ReadItems(response);
        items.Select(NameOf).Should().Equal("Alpha", "Charlie", "Delta");
    }

    [Fact]
    public async Task GetCollection_malformed_filter_returns_400_not_unfiltered_results()
    {
        Assert.SkipWhen(!Factory.SupportsQueryStringFilter, $"[{typeof(TFactory).Name}] does not support ?filter= query-string filter.");
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();

        var encoded = Uri.EscapeDataString("{\"Name\":");
        var response = await Client.GetAsync($"/api/widgets?filter={encoded}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GetCollection_unknown_filter_field_returns_400_not_unfiltered_results()
    {
        Assert.SkipWhen(!Factory.SupportsQueryStringFilter, $"[{typeof(TFactory).Name}] does not support ?filter= query-string filter.");
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();

        var encoded = Uri.EscapeDataString("{\"DoesNotExist\":\"Bravo\"}");
        var response = await Client.GetAsync($"/api/widgets?filter={encoded}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ============================================================================================
    // GET /api/widgets?q=... — request text is never a provider query (WEB-0074)
    // ============================================================================================

    // Each payload is hostile in some engine's dialect and meaningless in the others; the refusal does not depend on
    // which, so every adapter runs the same cases. Before the fix a relational adapter ran each one as SQL: the UNION
    // read sqlite_master, the stacked DROP removed the table, and "select " was executed as a whole statement.
    private static readonly string[] ProviderQueryPayloads =
    [
        "1=0) UNION SELECT name, sql FROM sqlite_master --",
        "1=0) UNION SELECT table_name, table_schema FROM information_schema.tables --",
        "1=1); DROP TABLE widgets_surface; --",
        "1=1; DROP TABLE widgets_surface; --",
        "select 1; drop table widgets_surface; --",
        "select * from widgets_surface",
        "1 = 1",
        "Bravo",
    ];

    [Fact]
    public async Task GetCollection_q_is_refused_and_never_runs_as_a_provider_query()
    {
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();

        foreach (var payload in ProviderQueryPayloads)
        {
            var response = await Client.GetAsync($"/api/widgets?q={Uri.EscapeDataString(payload)}");
            await ExpectFreeTextRefused(response, payload);
        }

        // Nothing ran: the table is still there and still holds every row.
        var after = await Client.GetAsync("/api/widgets");
        after.StatusCode.Should().Be(HttpStatusCode.OK, await after.Content.ReadAsStringAsync());
        (await ReadItems(after)).Should().HaveCount(3);
    }

    [Fact]
    public async Task BodyQuery_q_is_refused_and_never_runs_as_a_provider_query()
    {
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();

        foreach (var payload in ProviderQueryPayloads)
        {
            var response = await Client.PostAsJsonAsync($"/api/widgets/query?q={Uri.EscapeDataString(payload)}", new { });
            await ExpectFreeTextRefused(response, payload);
        }

        var after = await Client.GetAsync("/api/widgets");
        after.StatusCode.Should().Be(HttpStatusCode.OK, await after.Content.ReadAsStringAsync());
        (await ReadItems(after)).Should().HaveCount(3);
    }

    [Fact]
    public async Task GetCollection_blank_q_carries_no_text_and_is_ignored()
    {
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();

        foreach (var blank in new[] { "", "%20", "%20%20" })
        {
            var response = await Client.GetAsync($"/api/widgets?q={blank}");
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"q='{blank}' is not text");
            (await ReadItems(response)).Should().HaveCount(3);
        }
    }

    // The DATA-0096 section 7.5 escape hatch: a controller that declares AllowRawQuery makes ?q= the connector's own query
    // language. Its sibling WidgetController does not, so the same text is refused there.
    [Fact]
    public async Task RawQuery_controller_runs_q_as_a_provider_predicate_and_the_default_controller_refuses_it()
    {
        Assert.SkipWhen(!Factory.SupportsRawQuery, $"[{typeof(TFactory).Name}] does not confine raw provider queries.");
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();
        var predicate = Uri.EscapeDataString("1 = 1");

        var raw = await Client.GetAsync($"/api/raw-widgets?q={predicate}");
        raw.StatusCode.Should().Be(HttpStatusCode.OK, await raw.Content.ReadAsStringAsync());
        (await ReadItems(raw)).Should().HaveCount(3);

        // The text is the predicate: it narrows when it says so, which "returns everything" alone cannot show.
        var one = await Client.GetAsync($"/api/raw-widgets?q={Uri.EscapeDataString("\"Id\" = 'id2'")}");
        one.StatusCode.Should().Be(HttpStatusCode.OK, await one.Content.ReadAsStringAsync());
        (await ReadItems(one)).Select(NameOf).Should().Equal("Alpha");
        (await ReadItems(await Client.GetAsync($"/api/raw-widgets?q={Uri.EscapeDataString("1 = 0")}"))).Should().BeEmpty();

        var refused = await Client.GetAsync($"/api/widgets?q={predicate}");
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // NK-296: the adapter already applied LIMIT and OFFSET to a raw read; the endpoint must not page the page again.
    [Fact]
    public async Task RawQuery_controller_pages_past_the_first_page()
    {
        Assert.SkipWhen(!Factory.SupportsRawQuery, $"[{typeof(TFactory).Name}] does not confine raw provider queries.");
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();
        var predicate = Uri.EscapeDataString("1 = 1");

        var first = await Client.GetAsync($"/api/raw-widgets?q={predicate}&page=1&pageSize=2");
        var second = await Client.GetAsync($"/api/raw-widgets?q={predicate}&page=2&pageSize=2");
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        second.StatusCode.Should().Be(HttpStatusCode.OK, await second.Content.ReadAsStringAsync());

        var page1 = (await ReadItems(first)).Select(NameOf).ToArray();
        var page2 = (await ReadItems(second)).Select(NameOf).ToArray();
        page1.Should().HaveCount(2);
        page2.Should().HaveCount(1, "page 2 of three rows at two per page holds the third row");
        page1.Concat(page2).Should().BeEquivalentTo(new[] { "Alpha", "Bravo", "Charlie" });
        second.Headers.GetValues("X-Total-Count").Single().Should().Be("3");
    }

    [Fact]
    public async Task RawQuery_controller_still_runs_exactly_one_statement()
    {
        Assert.SkipWhen(!Factory.SupportsRawQuery, $"[{typeof(TFactory).Name}] does not confine raw provider queries.");
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();

        foreach (var payload in new[]
                 {
                     "1=1); DROP TABLE widgets_surface; --",
                     "1=1; DROP TABLE widgets_surface; --",
                     "select 1; drop table widgets_surface; --",
                 })
        {
            var response = await Client.GetAsync($"/api/raw-widgets?q={Uri.EscapeDataString(payload)}");
            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"q={payload}: {body}");
            body.Should().Contain("exactly one statement");
        }

        var after = await Client.GetAsync("/api/widgets");
        after.StatusCode.Should().Be(HttpStatusCode.OK, await after.Content.ReadAsStringAsync());
        (await ReadItems(after)).Should().HaveCount(3);
    }

    [Fact]
    public async Task RawQuery_controller_refuses_q_combined_with_a_filter()
    {
        Assert.SkipWhen(!Factory.SupportsQueryStringFilter, $"[{typeof(TFactory).Name}] does not support ?filter= query-string filter.");
        SkipIfUnavailable();
        await SeedAlphaBravoCharlie();

        var response = await Client.GetAsync(
            $"/api/raw-widgets?q={Uri.EscapeDataString("1 = 1")}&filter={Uri.EscapeDataString("{\"Name\":\"Bravo\"}")}");

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("code").GetString().Should().Be("web.read.freeTextNotComposable", body);
    }

    private static async Task ExpectFreeTextRefused(HttpResponseMessage response, string payload)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"q={payload} must be refused, not executed: {body}");
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("code").GetString().Should().Be("web.read.freeTextUnsupported", body);
        problem.RootElement.GetProperty("message").GetString().Should()
            .Contain("filter", "the refusal names the fix").And.Contain("IRequestOptionsHook");
        body.Should().NotContain("sqlite_master", "the refusal never echoes schema")
            .And.NotContain("information_schema");
    }

    // ============================================================================================
    // DELETE /api/widgets/bulk — delete many by ids body
    // ============================================================================================

    [Fact]
    public async Task DeleteMany_by_ids_body_removes_only_listed()
    {
        Assert.SkipWhen(!Factory.SupportsBulkDelete, $"[{typeof(TFactory).Name}] does not support DELETE /bulk.");
        SkipIfUnavailable();

        await UpsertWidget("keep-a", name: "KeepA");
        await UpsertWidget("delete-b", name: "DeleteB");
        await UpsertWidget("delete-c", name: "DeleteC");
        await UpsertWidget("keep-d", name: "KeepD");

        using var req = new HttpRequestMessage(HttpMethod.Delete, "/api/widgets/bulk")
        {
            Content = JsonContent.Create(new[] { "delete-b", "delete-c" })
        };
        var del = await Client.SendAsync(req);
        ((int)del.StatusCode).Should().BeOneOf(200, 204);

        var list = await ReadItems(await Client.GetAsync("/api/widgets"));
        var ids = list.Select(IdOf).ToHashSet();
        ids.Should().Contain(new[] { "keep-a", "keep-d" });
        ids.Should().NotContain(new[] { "delete-b", "delete-c" });
    }

    // ============================================================================================
    // DELETE /api/widgets?q=... — delete by query
    // ============================================================================================

    [Fact]
    public async Task DeleteByQuery_removes_matching_entities()
    {
        Assert.SkipWhen(!Factory.SupportsDeleteByQuery, $"[{typeof(TFactory).Name}] does not support DELETE ?q=.");
        SkipIfUnavailable();

        await UpsertWidget("dq-a", name: "Match");
        await UpsertWidget("dq-b", name: "Match");
        await UpsertWidget("dq-c", name: "Keep");

        var filter = JsonSerializer.Serialize(new { Name = "Match" });
        var encoded = Uri.EscapeDataString(filter);
        var del = await Client.DeleteAsync($"/api/widgets?q={encoded}");
        ((int)del.StatusCode).Should().BeOneOf(200, 204);

        var list = await ReadItems(await Client.GetAsync("/api/widgets"));
        list.Should().HaveCount(1);
        IdOf(list[0]).Should().Be("dq-c");
    }

    [Fact]
    public async Task DeleteByQuery_without_q_returns_400()
    {
        Assert.SkipWhen(!Factory.SupportsDeleteByQuery, $"[{typeof(TFactory).Name}] does not support DELETE ?q=.");
        SkipIfUnavailable();

        var del = await Client.DeleteAsync("/api/widgets");
        del.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ============================================================================================
    // DELETE /api/widgets/all — drop everything
    // ============================================================================================

    [Fact]
    public async Task DeleteAll_removes_every_entity()
    {
        Assert.SkipWhen(!Factory.SupportsDeleteAll, $"[{typeof(TFactory).Name}] does not support DELETE /all.");
        SkipIfUnavailable();

        await SeedAlphaBravoCharlie();
        (await ReadItems(await Client.GetAsync("/api/widgets"))).Should().HaveCount(3);

        var del = await Client.DeleteAsync("/api/widgets/all");
        ((int)del.StatusCode).Should().BeOneOf(200, 204);

        var list = await ReadItems(await Client.GetAsync("/api/widgets"));
        list.Should().BeEmpty();
    }

    // ============================================================================================
    // PATCH /api/widgets/{id} — JSON Patch (RFC 6902)
    // ============================================================================================

    [Fact]
    public async Task PatchJsonPatch_replace_updates_target_field()
    {
        Assert.SkipWhen(!Factory.SupportsJsonPatch, $"[{typeof(TFactory).Name}] does not support JSON Patch.");
        SkipIfUnavailable();

        await UpsertWidget("patch-jp", name: "Original", priority: 1);

        var ops = new object[]
        {
            new { op = "replace", path = "/name", value = (object)"Patched" },
            new { op = "replace", path = "/priority", value = (object)42 }
        };
        using var req = new HttpRequestMessage(HttpMethod.Patch, "/api/widgets/patch-jp");
        req.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(ops)));
        req.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("application/json-patch+json");
        var resp = await Client.SendAsync(req);
        ((int)resp.StatusCode).Should().BeOneOf(200, 204);

        var got = await Client.GetAsync("/api/widgets/patch-jp");
        var doc = await got.Content.ReadFromJsonAsync<JsonElement>();
        doc.GetProperty("name").GetString().Should().Be("Patched");
        doc.GetProperty("priority").GetInt32().Should().Be(42);
    }

    // ============================================================================================
    // PATCH /api/widgets/{id} — Merge Patch (RFC 7396)
    // ============================================================================================

    [Fact]
    public async Task PatchMergePatch_partial_object_merges_into_entity()
    {
        Assert.SkipWhen(!Factory.SupportsMergePatch, $"[{typeof(TFactory).Name}] does not support Merge Patch.");
        SkipIfUnavailable();

        await UpsertWidget("patch-merge", name: "Before", priority: 5);

        var body = new { name = "After" }; // priority untouched
        var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/merge-patch+json");
        using var req = new HttpRequestMessage(HttpMethod.Patch, "/api/widgets/patch-merge") { Content = content };
        var resp = await Client.SendAsync(req);
        ((int)resp.StatusCode).Should().BeOneOf(200, 204);

        var got = await Client.GetAsync("/api/widgets/patch-merge");
        var doc = await got.Content.ReadFromJsonAsync<JsonElement>();
        doc.GetProperty("name").GetString().Should().Be("After");
        doc.GetProperty("priority").GetInt32().Should().Be(5);
    }

    // ============================================================================================
    // PATCH /api/widgets/{id} — Partial JSON (application/json fallback)
    // ============================================================================================

    [Fact]
    public async Task PatchPartialJson_partial_object_updates_listed_fields_only()
    {
        Assert.SkipWhen(!Factory.SupportsPartialPatch, $"[{typeof(TFactory).Name}] does not support Partial JSON Patch.");
        SkipIfUnavailable();

        await UpsertWidget("patch-partial", name: "Initial", priority: 10);

        var body = new { priority = 99 };
        using var req = new HttpRequestMessage(HttpMethod.Patch, "/api/widgets/patch-partial")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        var resp = await Client.SendAsync(req);
        ((int)resp.StatusCode).Should().BeOneOf(200, 204);

        var got = await Client.GetAsync("/api/widgets/patch-partial");
        var doc = await got.Content.ReadFromJsonAsync<JsonElement>();
        doc.GetProperty("priority").GetInt32().Should().Be(99);
        doc.GetProperty("name").GetString().Should().Be("Initial");
    }

    [Fact]
    public async Task PatchJsonPatch_against_missing_id_returns_404()
    {
        Assert.SkipWhen(!Factory.SupportsJsonPatch, $"[{typeof(TFactory).Name}] does not support JSON Patch.");
        SkipIfUnavailable();

        var ops = new[] { new { op = "replace", path = "/name", value = "Nope" } };
        var content = new StringContent(JsonSerializer.Serialize(ops), Encoding.UTF8);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json-patch+json");
        using var req = new HttpRequestMessage(HttpMethod.Patch, "/api/widgets/does-not-exist") { Content = content };
        var resp = await Client.SendAsync(req);
        ((int)resp.StatusCode).Should().BeOneOf(404, 400);
    }

    // ============================================================================================
    // Helpers
    // ============================================================================================

    private async Task SeedAlphaBravoCharlie()
    {
        await UpsertWidget("id1", name: "Charlie");
        await UpsertWidget("id2", name: "Alpha");
        await UpsertWidget("id3", name: "Bravo");
    }

    // WEB-0073: governed PUT + the PATCH content-type dialects. These are web-layer faces over the
    // same upsert/patch pipeline, so they run against every adapter without capability gating.

    [Fact]
    public async Task Put_with_route_id_creates_entity()
    {
        SkipIfUnavailable();

        var response = await Client.PutAsJsonAsync("/api/widgets/put-new", new { name = "PutCreated", priority = 7 });

        response.IsSuccessStatusCode.Should().BeTrue();
        var got = await Client.GetAsync("/api/widgets/put-new");
        got.IsSuccessStatusCode.Should().BeTrue();
        var doc = await got.Content.ReadFromJsonAsync<JsonElement>();
        IdOf(doc).Should().Be("put-new");
        NameOf(doc).Should().Be("PutCreated");
        doc.GetProperty("priority").GetInt32().Should().Be(7);
    }

    [Fact]
    public async Task Put_replaces_existing_entity()
    {
        SkipIfUnavailable();
        await UpsertWidget("put-replace", name: "Before", priority: 1);

        var response = await Client.PutAsJsonAsync("/api/widgets/put-replace", new { name = "After", priority = 42 });

        response.IsSuccessStatusCode.Should().BeTrue();
        var got = await Client.GetAsync("/api/widgets/put-replace");
        var doc = await got.Content.ReadFromJsonAsync<JsonElement>();
        IdOf(doc).Should().Be("put-replace");
        NameOf(doc).Should().Be("After");
        doc.GetProperty("priority").GetInt32().Should().Be(42);
    }

    [Fact]
    public async Task Put_body_id_disagreeing_with_route_fails_409()
    {
        SkipIfUnavailable();
        await UpsertWidget("put-mismatch", name: "Anchor");

        var response = await Client.PutAsJsonAsync("/api/widgets/put-mismatch", new { id = "other-widget", name = "Clash" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("web.put.idMismatch");
        // the corrective rejects the request; the anchored entity is untouched
        var got = await Client.GetAsync("/api/widgets/put-mismatch");
        NameOf((await got.Content.ReadFromJsonAsync<JsonElement>())).Should().Be("Anchor");
    }

    [Fact]
    public async Task Put_body_id_matching_route_is_accepted()
    {
        SkipIfUnavailable();

        var response = await Client.PutAsJsonAsync("/api/widgets/put-agree", new { id = "put-agree", name = "Agreed", priority = 3 });

        response.IsSuccessStatusCode.Should().BeTrue();
        var got = await Client.GetAsync("/api/widgets/put-agree");
        NameOf((await got.Content.ReadFromJsonAsync<JsonElement>())).Should().Be("Agreed");
    }

    [Fact]
    public async Task Patch_merge_patch_null_clears_optional_field()
    {
        SkipIfUnavailable();
        await UpsertWidget("patch-clear", name: "ToClear");

        using var req = new HttpRequestMessage(HttpMethod.Patch, "/api/widgets/patch-clear")
        {
            Content = new StringContent("""{"name": null}""", Encoding.UTF8, "application/merge-patch+json")
        };
        var response = await Client.SendAsync(req);
        response.IsSuccessStatusCode.Should().BeTrue();

        var got = await Client.GetAsync("/api/widgets/patch-clear");
        var doc = await got.Content.ReadFromJsonAsync<JsonElement>();
        (doc.TryGetProperty("name", out var n) ? n.ValueKind : JsonValueKind.Undefined)
            .Should().BeOneOf(JsonValueKind.Null, JsonValueKind.Undefined);
    }

    [Fact]
    public async Task Patch_partial_json_sets_provided_fields_only()
    {
        SkipIfUnavailable();
        await UpsertWidget("patch-partial", name: "KeepName", priority: 5);

        using var req = new HttpRequestMessage(HttpMethod.Patch, "/api/widgets/patch-partial")
        {
            Content = new StringContent("""{"priority": 6}""", Encoding.UTF8, "application/json")
        };
        var response = await Client.SendAsync(req);
        response.IsSuccessStatusCode.Should().BeTrue();

        var got = await Client.GetAsync("/api/widgets/patch-partial");
        var doc = await got.Content.ReadFromJsonAsync<JsonElement>();
        NameOf(doc).Should().Be("KeepName");
        doc.GetProperty("priority").GetInt32().Should().Be(6);
    }

    private async Task SeedWidgetsWithSightings()
    {
        await UpsertWidget("a", name: "Alpha", sightings:
        [
            new() { Location = "Madrid", LastChangedAt = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero) },
            new() { Location = "Paris", LastChangedAt = new DateTimeOffset(2024, 6, 1, 0, 0, 0, TimeSpan.Zero) }
        ]);
        await UpsertWidget("b", name: "Bravo", sightings:
        [
            new() { Location = "Tokyo", LastChangedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) }
        ]);
        await UpsertWidget("c", name: "Charlie", sightings:
        [
            new() { Location = "Berlin", LastChangedAt = new DateTimeOffset(2025, 6, 1, 0, 0, 0, TimeSpan.Zero) }
        ]);
        await UpsertWidget("d", name: "Delta", sightings:
        [
            new() { Location = "London", LastChangedAt = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero) }
        ]);
        await UpsertWidget("e", name: "Echo", sightings:
        [
            new() { Location = "Cairo", LastChangedAt = new DateTimeOffset(2023, 1, 1, 0, 0, 0, TimeSpan.Zero) }
        ]);
    }

    private async Task UpsertWidget(string id, string? name = null, int priority = 0, List<Sighting>? sightings = null)
    {
        await Widget.Upsert(new Widget
        {
            Id = id,
            Name = name ?? id,
            Priority = priority,
            Sightings = sightings ?? new List<Sighting>()
        });
    }

    protected static string? NameOf(JsonElement e)
        => e.TryGetProperty("name", out var n) ? n.GetString() : null;

    protected static string? IdOf(JsonElement e)
        => e.TryGetProperty("id", out var i) ? i.GetString() : null;

    protected static async Task<List<JsonElement>> ReadItems(HttpResponseMessage response)
    {
        var raw = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(raw)) return new List<JsonElement>();

        var doc = JsonDocument.Parse(raw).RootElement.Clone();
        if (doc.ValueKind == JsonValueKind.Array)
        {
            return doc.EnumerateArray().ToList();
        }
        if (doc.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            return items.EnumerateArray().ToList();
        }
        throw new InvalidOperationException(
            $"Unexpected response shape: {raw[..Math.Min(200, raw.Length)]}");
    }
}
