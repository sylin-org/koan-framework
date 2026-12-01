using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core;
using Microsoft.Data.Sqlite;
using ParadigmShift.Domain;

namespace Koan.Samples.ParadigmShift.Tests;

/// <summary>
/// The showcase's three acts against the sample's real application body: adopt a table another system owns, project
/// the one Order Entity to REST, OpenAPI, the reactive client, Studio, and MCP, then cut over to a Koan document store
/// and keep serving the same requests with no application change.
/// </summary>
public sealed class ParadigmShiftGoldenPathSpec
{
    private const string SeededEmail = "buyer@juniper-tools.example";

    private static readonly string[] AllOrders = ["SO-1001", "SO-1002", "SO-1003", "SO-1004"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task One_order_entity_adopts_a_legacy_table_projects_every_surface_and_cuts_over_without_a_code_change()
    {
        await using var desk = await OrderDeskHost.Start(Ct);
        using var client = desk.CreateClient();

        // ---- Act 1: adopt. Koan binds the foreign flat table natively and decodes its legacy encodings.
        var report = await Order.Schema.Investigate(Ct);
        report.Layout.Should().Be(SchemaInvestigationCodes.LayoutColumns);
        report.Paradigm.Should().Be(SchemaParadigm.RelationalFlatColumns);
        report.ReadsServiceable.Should().BeTrue(Describe(report));
        report.WritesServiceable.Should().BeTrue(Describe(report));
        report.PrimaryKey.Should().Equal("order_no");
        report.Properties.Should().OnlyContain(binding => binding.State == SchemaBindingState.Bound, Describe(report));
        var bindings = report.Properties.ToDictionary(binding => binding.Property, StringComparer.Ordinal);
        bindings[nameof(Order.Id)].Column.Should().Be("order_no");
        bindings[nameof(Order.Customer)].Column.Should().Be("cust_name");
        bindings[nameof(Order.Email)].Column.Should().Be("cust_email");
        bindings[nameof(Order.AmountCents)].Column.Should().Be("amount_cents");
        bindings[nameof(Order.Rush)].Column.Should().Be("rush_flag");
        bindings[nameof(Order.OrderedOn)].Column.Should().Be("order_date");
        bindings[nameof(Order.Status)].Column.Should().Be("status_cd");
        report.Columns.Select(column => column.Name)
            .Should().Contain(new[] { "order_no", "status_cd", "rush_flag", "order_date" });
        report.Columns.Where(column => column.BoundTo is null).Select(column => column.Name)
            .Should().BeEmpty(Describe(report));

        var juniper = await Order.Get("SO-1002", Ct);
        juniper.Should().NotBeNull();
        juniper!.Customer.Should().Be("Juniper Tools");
        juniper.Email.Should().Be(SeededEmail);
        juniper.AmountCents.Should().Be(48800);
        juniper.Rush.Should().BeTrue();
        juniper.OrderedOn.Should().Be(new DateOnly(2024, 11, 5));
        juniper.Status.Should().Be(OrderStatus.New);
        (await Order.Get("SO-1003", Ct))!.Status.Should().Be(OrderStatus.Shipped);
        (await Order.Query(order => order.Rush == true, Ct)).Select(order => order.Id)
            .Should().BeEquivalentTo(new[] { "SO-1002", "SO-1004" });

        // ---- Act 2: project. REST, transitions, PII redaction, OpenAPI 3.1, client.mjs watch(), Studio, MCP.
        using var list = await GetJson(client, "/api/orders");
        list.RootElement.EnumerateArray().Select(order => order.GetProperty("id").GetString())
            .Should().BeEquivalentTo(AllOrders);
        list.RootElement.EnumerateArray().Count(order => order.TryGetProperty("email", out _)).Should().Be(0);
        list.RootElement.GetRawText().Should().NotContain(SeededEmail);

        using var one = await GetJson(client, "/api/orders/SO-1002");
        one.RootElement.GetProperty("customer").GetString().Should().Be("Juniper Tools");
        one.RootElement.GetProperty("rush").GetBoolean().Should().BeTrue();
        one.RootElement.GetProperty("orderedOn").GetString().Should().Be("2024-11-05");
        one.RootElement.GetProperty("status").GetString().Should().Be(nameof(OrderStatus.New));
        one.RootElement.TryGetProperty("email", out _).Should().BeFalse();
        one.RootElement.GetRawText().Should().NotContain(SeededEmail);

        using (var approve = await client.PostAsync("/api/orders/SO-1001/approve", content: null, Ct))
        {
            approve.StatusCode.Should().Be(HttpStatusCode.OK, await approve.Content.ReadAsStringAsync(Ct));
        }
        (await LegacyStatus(desk, "SO-1001")).Should().Be("A");

        using (var refused = await client.PostAsync("/api/orders/SO-1003/approve", content: null, Ct))
        {
            refused.StatusCode.Should().Be(HttpStatusCode.Conflict, await refused.Content.ReadAsStringAsync(Ct));
        }
        (await LegacyStatus(desk, "SO-1003")).Should().Be("S");

        using var openApi = await GetJson(client, "/openapi/v1.json");
        openApi.RootElement.GetProperty("openapi").GetString().Should().StartWith("3.1");
        openApi.RootElement.GetProperty("paths").EnumerateObject().Select(path => path.Name)
            .Should().Contain(path => path.StartsWith("/api/orders", StringComparison.Ordinal));

        using (var script = await client.GetAsync("/_koan/client.mjs", Ct))
        {
            script.StatusCode.Should().Be(HttpStatusCode.OK);
            var source = await script.Content.ReadAsStringAsync(Ct);
            source.Should().Contain("orders: createEntityClient({ route: \"/api/orders\"");
            source.Should().Contain("api.watch = ");
        }

        using (var studio = await client.SendAsync(AsDeveloper(HttpMethod.Get, "/_koan"), Ct))
        {
            studio.StatusCode.Should().Be(HttpStatusCode.OK);
            studio.Content.Headers.ContentType?.MediaType.Should().Be("text/html");
        }

        using (var studioSchema = await client.SendAsync(AsDeveloper(HttpMethod.Get, "/_koan/studio/schema?entity=Order"), Ct))
        {
            studioSchema.StatusCode.Should().Be(HttpStatusCode.OK);
            (await studioSchema.Content.ReadAsStringAsync(Ct)).Should().Contain("status_cd").And.Contain("cust_email");
        }

        var tools = await Mcp(client, "tools/list", null);
        tools.GetProperty("tools").EnumerateArray().Select(tool => tool.GetProperty("name").GetString())
            .Should().Contain(new[] { "order_collection", "order_get_by_id", "order_approve", "order_ship", "order_cancel" });
        await AgentReadsAreRedacted(client);

        var approvedByAgent = await Mcp(client, "tools/call", """{"name":"order_approve","arguments":{"id":"SO-1002"}}""");
        IsError(approvedByAgent).Should().BeFalse(approvedByAgent.GetRawText());
        var agentText = approvedByAgent.GetProperty("content")[0].GetProperty("text").GetString()!;
        agentText.Should().Contain(nameof(OrderStatus.Approved)).And.NotContain(SeededEmail);
        (await LegacyStatus(desk, "SO-1002")).Should().Be("A");

        // ---- Act 3: cut over. The Cutover package copies, verifies, and activates the Document target live.
        using (var cutover = await client.PostAsync("/api/cutover", content: null, Ct))
        {
            var body = await cutover.Content.ReadAsStringAsync(Ct);
            cutover.StatusCode.Should().Be(HttpStatusCode.OK, body);
            using var receipt = JsonDocument.Parse(body);
            Property(receipt.RootElement, "entities").EnumerateArray()
                .Should().Contain(entity => Property(entity, "count").GetInt64() == AllOrders.Length, body);
        }

        (await Order.Schema.Investigate(Ct)).Layout.Should().Be(SchemaInvestigationCodes.LayoutDocument);

        using var afterList = await GetJson(client, "/api/orders");
        afterList.RootElement.EnumerateArray().Select(order => order.GetProperty("id").GetString())
            .Should().BeEquivalentTo(AllOrders);
        afterList.RootElement.EnumerateArray().Count(order => order.TryGetProperty("email", out _)).Should().Be(0);

        using var moved = await GetJson(client, "/api/orders/SO-1001");
        moved.RootElement.GetProperty("status").GetString().Should().Be(nameof(OrderStatus.Approved));
        moved.RootElement.GetProperty("orderedOn").GetString().Should().Be("2024-11-04");
        moved.RootElement.TryGetProperty("email", out _).Should().BeFalse();
        (await Order.Get("SO-1001", Ct))!.Email.Should().Be("orders@harbor-bakery.example");

        using (var ship = await client.PostAsync("/api/orders/SO-1001/ship", content: null, Ct))
        {
            ship.StatusCode.Should().Be(HttpStatusCode.OK, await ship.Content.ReadAsStringAsync(Ct));
        }
        using (var stillRefused = await client.PostAsync("/api/orders/SO-1003/approve", content: null, Ct))
        {
            stillRefused.StatusCode.Should().Be(HttpStatusCode.Conflict, await stillRefused.Content.ReadAsStringAsync(Ct));
        }

        var shippedByAgent = await Mcp(client, "tools/call", """{"name":"order_ship","arguments":{"id":"SO-1002"}}""");
        IsError(shippedByAgent).Should().BeFalse(shippedByAgent.GetRawText());
        shippedByAgent.GetProperty("content")[0].GetProperty("text").GetString()
            .Should().Contain(nameof(OrderStatus.Shipped)).And.NotContain(SeededEmail);
        (await Order.Get("SO-1002", Ct))!.Status.Should().Be(OrderStatus.Shipped);
        await AgentReadsAreRedacted(client);

        // The target holds Koan's document layout; the legacy table is left exactly as the old system last saw it.
        (await TableColumns(desk.NextPath, "legacy_orders")).Should().Equal("Id", "Json");
        (await RowCount(desk.NextPath, "legacy_orders")).Should().Be(AllOrders.Length);
        (await LegacyStatus(desk, "SO-1001")).Should().Be("A");
        (await LegacyStatus(desk, "SO-1002")).Should().Be("A");
        (await Tables(desk.LegacyPath)).Should().Equal("legacy_orders");
    }

    // The agent's read tools project the same redacted Order the REST surface does.
    private static async Task AgentReadsAreRedacted(HttpClient client)
    {
        var byId = await Mcp(client, "tools/call", """{"name":"order_get_by_id","arguments":{"id":"SO-1002"}}""");
        IsError(byId).Should().BeFalse(byId.GetRawText());
        byId.GetProperty("content")[0].GetProperty("text").GetString()
            .Should().Contain("Juniper Tools").And.NotContain(SeededEmail);
        byId.GetRawText().Should().NotContain(SeededEmail);

        var collection = await Mcp(client, "tools/call", """{"name":"order_collection","arguments":{}}""");
        IsError(collection).Should().BeFalse(collection.GetRawText());
        collection.GetProperty("content")[0].GetProperty("text").GetString()
            .Should().Contain("Juniper Tools").And.NotContain(SeededEmail);
        collection.GetRawText().Should().NotContain(SeededEmail);
    }

    private static JsonElement Property(JsonElement element, string name)
        => element.EnumerateObject().First(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static bool IsError(JsonElement result)
        => result.TryGetProperty("isError", out var flag) && flag.ValueKind == JsonValueKind.True;

    private static HttpRequestMessage AsDeveloper(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add(OrderDeskHost.StudioUserHeader, "developer");
        return request;
    }

    private static async Task<JsonDocument> GetJson(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body);
    }

    private static async Task<JsonElement> Mcp(HttpClient client, string method, string? parameters)
    {
        var envelope = parameters is null
            ? $$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}"}"""
            : $$"""{"jsonrpc":"2.0","id":1,"method":"{{method}}","params":{{parameters}}}""";
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(envelope, Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("application/json"));
        request.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("text/event-stream"));
        using var response = await client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var reply = JsonDocument.Parse(body);
        reply.RootElement.TryGetProperty("result", out var result).Should().BeTrue(body);
        return result.Clone();
    }

    private static async Task<string?> LegacyStatus(OrderDeskHost desk, string orderNo)
    {
        await using var connection = new SqliteConnection($"Data Source={desk.LegacyPath};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT status_cd FROM legacy_orders WHERE order_no = $id";
        command.Parameters.AddWithValue("$id", orderNo);
        return (string?)await command.ExecuteScalarAsync(Ct);
    }

    private static async Task<string[]> TableColumns(string path, string table)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{table}\")";
        var columns = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) columns.Add(reader.GetString(1));
        return columns.ToArray();
    }

    private static async Task<long> RowCount(string path, string table)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<string[]> Tables(string path)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name";
        var tables = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) tables.Add(reader.GetString(0));
        return tables.ToArray();
    }

    private static string Describe(SchemaInvestigationReport report)
        => string.Join(Environment.NewLine, report.Findings.Select(finding =>
            $"[{finding.Severity}] {finding.Code} ({finding.Subject}): {finding.Detail}"));
}
