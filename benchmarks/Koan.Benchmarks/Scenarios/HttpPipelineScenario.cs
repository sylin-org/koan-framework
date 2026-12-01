using System.Net;
using System.Text.Json;
using Koan.Benchmarks.Data;
using Koan.Benchmarks.Harness;
using Koan.Benchmarks.Hosting;
using Koan.Benchmarks.Model;
using Koan.Data.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;

namespace Koan.Benchmarks.Scenarios;

/// <summary>
/// (a) The cost of Koan's HTTP surface. A raw ASP.NET Core minimal API reading SQLite through ADO.NET is the
/// baseline; <c>EntityController&lt;BenchCustomer&gt;</c> answers the same reads with wire redaction of the
/// <c>[Pii]</c> email and a <c>[Version]</c> ETag. Both hosts run in one process on the in-memory test server
/// against the same SQLite file holding the same 1,000 customers, and both answer with the same fields: the raw
/// endpoint simply never selects the email and writes the ETag by hand. The seed switches the file to WAL before the raw
/// side reads it, so both sides read the journal mode Koan's SQLite posture applies; the per-connection PRAGMAs Koan
/// issues on every open (busy_timeout, synchronous) are its own cost and stay inside the measurement.
/// </summary>
internal sealed class HttpPipelineScenario : IBenchmarkScenario
{
    private static readonly BenchmarkCase RawGet = new("http-pipeline/raw-get-by-id", "Minimal API + ADO.NET: GET one customer by id (ETag written by hand)");
    private static readonly BenchmarkCase KoanGet = new("http-pipeline/koan-get-by-id", "EntityController<T>: GET one customer by id ([Pii] redacted, ETag from [Version])");
    private static readonly BenchmarkCase RawList = new("http-pipeline/raw-list", "Minimal API + ADO.NET: GET a page of 50 customers");
    private static readonly BenchmarkCase KoanList = new("http-pipeline/koan-list", "EntityController<T>: GET a page of 50 customers ([Pii] redacted)");

    public string Group => BenchmarkConstants.Groups.HttpPipeline;

    public string Description =>
        "Raw ASP.NET Core minimal API + Microsoft.Data.Sqlite ADO.NET versus Koan EntityController<T> over SQLite " +
        $"({BenchmarkConstants.Http.Customers:N0} identical rows, in-process TestServer, sequential requests).";

    public IReadOnlyList<BenchmarkCase> Cases { get; } = [RawGet, KoanGet, RawList, KoanList];

    public async Task Run(ScenarioRun run, CancellationToken ct)
    {
        var settings = BenchHostSettings.Sqlite(run.Workspace, "http-pipeline.db");
        var ids = Enumerable.Range(0, BenchmarkConstants.Http.RotatingIds)
            .Select(i => SyntheticData.CustomerId(i * (BenchmarkConstants.Http.Customers / BenchmarkConstants.Http.RotatingIds)))
            .ToArray();

        ConsoleReport.Setup($"seeding {BenchmarkConstants.Http.Customers:N0} raw rows");
        await SeedRaw(settings.ConnectionString, ct);

        await using (var raw = await BenchHost.StartRaw(settings, app => MapRaw(app, settings.ConnectionString), ct))
        {
            using var client = raw.CreateClient();
            var getPath = (int i) => $"/{BenchmarkConstants.Http.RawRoute}/{ids[i % ids.Length]}";
            var listPath = $"/{BenchmarkConstants.Http.RawRoute}?page=1&size={BenchmarkConstants.Http.ListPageSize}";

            if (await Verify(client, getPath(0), Expect.One(ids[0]), ct) is { } getRefusal) run.Fail(RawGet, getRefusal);
            else await run.Measure(RawGet, IterationPlans.HttpRequest(run.Mode), i => Get(client, getPath(i), ct), ct);

            if (await Verify(client, listPath, Expect.Page, ct) is { } listRefusal) run.Fail(RawList, listRefusal);
            else await run.Measure(RawList, IterationPlans.HttpRequest(run.Mode), _ => Get(client, listPath, ct), ct);
        }

        await using (var koan = await BenchHost.StartKoan(settings, ct))
        {
            ConsoleReport.Setup($"seeding {BenchmarkConstants.Http.Customers:N0} Koan rows");
            using (koan.Enter())
            {
                await BenchCustomer.UpsertMany(Customers(), ct);
                var stored = await BenchCustomer.Count.Exact(ct);
                run.Note(KoanGet, "rows", stored.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            using var client = koan.CreateClient();
            var getPath = (int i) => $"/{BenchmarkConstants.Http.KoanRoute}/{ids[i % ids.Length]}";
            var listPath = $"/{BenchmarkConstants.Http.KoanRoute}?page=1&size={BenchmarkConstants.Http.ListPageSize}";

            if (await Verify(client, getPath(0), Expect.One(ids[0]), ct) is { } getRefusal) run.Fail(KoanGet, getRefusal);
            else
            {
                run.Note(KoanGet, "verified", "200 OK, ETag present, the requested id, no email in the body");
                await run.Measure(KoanGet, IterationPlans.HttpRequest(run.Mode), i => Get(client, getPath(i), ct), ct);
            }

            if (await Verify(client, listPath, Expect.Page, ct) is { } listRefusal) run.Fail(KoanList, listRefusal);
            else
            {
                run.Note(KoanList, "verified", $"200 OK, {BenchmarkConstants.Http.ListPageSize} items, no email in the body");
                await run.Measure(KoanList, IterationPlans.HttpRequest(run.Mode), _ => Get(client, listPath, ct), ct);
            }
        }

        SqliteConnection.ClearAllPools();
    }

    private static IEnumerable<BenchCustomer> Customers()
    {
        for (var i = 0; i < BenchmarkConstants.Http.Customers; i++)
        {
            yield return new BenchCustomer
            {
                Id = SyntheticData.CustomerId(i),
                Name = SyntheticData.CustomerName(i),
                Email = SyntheticData.CustomerEmail(i),
                Tier = SyntheticData.CustomerTier(i),
            };
        }
    }

    private static async Task SeedRaw(string connectionString, CancellationToken ct)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(ct);
        await using (var create = connection.CreateCommand())
        {
            create.CommandText = $"""
                CREATE TABLE {BenchmarkConstants.Http.RawTable} (
                    id TEXT NOT NULL PRIMARY KEY,
                    name TEXT NOT NULL,
                    email TEXT NOT NULL,
                    tier INTEGER NOT NULL,
                    version INTEGER NOT NULL
                );
                """;
            await create.ExecuteNonQueryAsync(ct);
        }

        // The journal mode lives in the file and persists: the raw cases are measured before any Koan host opens the
        // file, so without this they would read a rollback-journal file while Koan reads the WAL file it switched to.
        await using (var wal = connection.CreateCommand())
        {
            wal.CommandText = BenchmarkConstants.Http.WalJournalPragma;
            await wal.ExecuteNonQueryAsync(ct);
        }

        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);
        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText =
            $"INSERT INTO {BenchmarkConstants.Http.RawTable} (id, name, email, tier, version) VALUES ($id, $name, $email, $tier, 1)";
        var id = insert.Parameters.Add("$id", SqliteType.Text);
        var name = insert.Parameters.Add("$name", SqliteType.Text);
        var email = insert.Parameters.Add("$email", SqliteType.Text);
        var tier = insert.Parameters.Add("$tier", SqliteType.Integer);
        for (var i = 0; i < BenchmarkConstants.Http.Customers; i++)
        {
            id.Value = SyntheticData.CustomerId(i);
            name.Value = SyntheticData.CustomerName(i);
            email.Value = SyntheticData.CustomerEmail(i);
            tier.Value = SyntheticData.CustomerTier(i);
            await insert.ExecuteNonQueryAsync(ct);
        }

        await transaction.CommitAsync(ct);
    }

    /// <summary>The baseline: what a careful hand-written endpoint does, and nothing more.</summary>
    private static void MapRaw(WebApplication app, string connectionString)
    {
        app.MapGet($"/{BenchmarkConstants.Http.RawRoute}/{{id}}", async (string id, HttpContext http, CancellationToken ct) =>
        {
            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT id, name, tier, version FROM {BenchmarkConstants.Http.RawTable} WHERE id = $id";
            command.Parameters.AddWithValue("$id", id);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return Results.NotFound();

            var customer = new RawCustomer(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt64(3));
            http.Response.Headers.ETag = $"\"{customer.Version}\"";
            return Results.Ok(customer);
        });

        app.MapGet($"/{BenchmarkConstants.Http.RawRoute}", async (int? page, int? size, CancellationToken ct) =>
        {
            var take = Math.Clamp(size ?? BenchmarkConstants.Http.ListPageSize, 1, BenchmarkConstants.Http.Customers);
            var skip = (Math.Max(page ?? 1, 1) - 1) * take;
            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText =
                $"SELECT id, name, tier, version FROM {BenchmarkConstants.Http.RawTable} LIMIT $take OFFSET $skip";
            command.Parameters.AddWithValue("$take", take);
            command.Parameters.AddWithValue("$skip", skip);
            await using var reader = await command.ExecuteReaderAsync(ct);
            var customers = new List<RawCustomer>(take);
            while (await reader.ReadAsync(ct))
                customers.Add(new RawCustomer(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt64(3)));
            return Results.Ok(customers);
        });
    }

    /// <summary>
    /// The correctness gate run before a case is measured: a 200, no email in the body, and the same work on both sides
    /// of a pair - a get answers an object carrying the requested id and an ETag; a list answers exactly
    /// <see cref="BenchmarkConstants.Http.ListPageSize"/> items. A refusal is reported as the case's failure reason
    /// instead of a number.
    /// </summary>
    private static async Task<string?> Verify(HttpClient client, string path, Expect expect, CancellationToken ct)
    {
        using var response = await client.GetAsync(path, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode != HttpStatusCode.OK)
            return Failures.Truncate($"GET {path} answered {(int)response.StatusCode}: {body}");
        if (body.Contains(BenchmarkConstants.Http.EmailDomain, StringComparison.OrdinalIgnoreCase))
            return $"GET {path} disclosed an email address; the [Pii] redaction did not hold";

        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(body);
            root = document.RootElement.Clone();
        }
        catch (JsonException failure)
        {
            return Failures.Truncate($"GET {path} answered a body that is not JSON ({failure.Message}): {body}");
        }

        if (expect.Id is { } expectedId)
        {
            if (response.Headers.ETag is null)
                return $"GET {path} answered without an ETag";
            var id = root.ValueKind == JsonValueKind.Object &&
                     TryProperty(root, BenchmarkConstants.Http.IdProperty, out var idElement) &&
                     idElement.ValueKind == JsonValueKind.String
                ? idElement.GetString()
                : null;
            return string.Equals(id, expectedId, StringComparison.Ordinal)
                ? null
                : Failures.Truncate($"GET {path} answered id '{id ?? "(none)"}', expected '{expectedId}': {body}");
        }

        // A collection answers either a bare JSON array or an envelope carrying the page in "items".
        JsonElement items = default;
        if (root.ValueKind == JsonValueKind.Array)
            items = root;
        else if (root.ValueKind == JsonValueKind.Object &&
                 TryProperty(root, BenchmarkConstants.Http.ItemsProperty, out var envelope))
            items = envelope;
        if (items.ValueKind != JsonValueKind.Array)
            return Failures.Truncate($"GET {path} answered no item array: {body}");

        var count = items.GetArrayLength();
        return count == BenchmarkConstants.Http.ListPageSize
            ? null
            : $"GET {path} answered {count} items, expected {BenchmarkConstants.Http.ListPageSize}; the pair would time different payloads";
    }

    private static bool TryProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>What a verified answer must carry: one entity with this id, or one full page.</summary>
    private readonly record struct Expect(string? Id)
    {
        public static Expect Page => new(null);

        public static Expect One(string id) => new(id);
    }

    private static async ValueTask Get(HttpClient client, string path, CancellationToken ct)
    {
        using var response = await client.GetAsync(path, ct);
        await response.Content.ReadAsByteArrayAsync(ct);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException($"GET {path} answered {(int)response.StatusCode} during measurement.");
    }

    private sealed record RawCustomer(string Id, string Name, int Tier, long Version);
}
