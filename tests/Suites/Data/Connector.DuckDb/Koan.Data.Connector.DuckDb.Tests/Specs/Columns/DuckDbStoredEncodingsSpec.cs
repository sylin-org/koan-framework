using DuckDB.NET.Data;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Testing.Integration;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.DuckDb.Tests.Specs.Columns;

/// <summary>
/// DATA-0183 (T3b): declared <c>[Stored(...)]</c> encodings over native DuckDB column types a foreign writer owns: a
/// <c>'Y'/'N'</c> boolean pair in a <c>VARCHAR</c>, a <c>-1/0</c> boolean pair in an <c>INTEGER</c>, a <c>yyyyMMdd</c>
/// date in a <c>VARCHAR</c> and epoch milliseconds in a <c>BIGINT</c>. Each seeded row hydrates to its literal, Koan writes
/// back the foreign writer's raw form, the order-preserving encodings push down, and an unrecognized stored value fails
/// with a <see cref="StoredValueException"/> whose message and exception text never carry the value.
/// </summary>
public sealed class DuckDbStoredEncodingsSpec
{
    private const string TableName = "legacy_stored_accounts";
    private const string SourceName = "LegacyStored";
    private const string UnrecognizedToken = "MAYBE-7f3c";

    [Fact(DisplayName = "DuckDb Columns: [Stored] bool pairs, Format and Epoch hydrate, write the raw form back and push down")]
    public async Task Declared_encodings_hydrate_write_back_raw_forms_and_push_down()
    {
        var dbPath = NewDatabasePath();
        var cs = $"Data Source={dbPath}";
        try
        {
            await Seed(cs, """
                ('acc-1', 'Y', -1, '20240301', 1709281800000),
                ('acc-2', 'N', 0, '20240305', 1709657100000)
                """);

            await using var host = await Boot(cs);
            using var scope = host.Enter();

            // 1. The foreign writer's forms hydrate to their literals.
            var first = (await LegacyAccount.Get("acc-1"))!;
            first.Should().NotBeNull();
            first.Active.Should().BeTrue();
            first.Flagged.Should().BeTrue();
            first.OpenedOn.Should().Be(new DateOnly(2024, 3, 1));
            first.CreatedAt.Should().Be(new DateTimeOffset(2024, 3, 1, 8, 30, 0, TimeSpan.Zero));

            var second = (await LegacyAccount.Get("acc-2"))!;
            second.Active.Should().BeFalse();
            second.Flagged.Should().BeFalse();
            second.OpenedOn.Should().Be(new DateOnly(2024, 3, 5));
            second.CreatedAt.Should().Be(new DateTimeOffset(2024, 3, 5, 16, 45, 0, TimeSpan.Zero));

            // 2. Koan writes the raw forms back: an update in place and an insert.
            first.Active = false;
            first.Flagged = false;
            await first.Save();

            await new LegacyAccount
            {
                Id = "acc-3",
                Active = true,
                Flagged = true,
                OpenedOn = new DateOnly(2024, 3, 15),
                CreatedAt = new DateTimeOffset(2024, 3, 15, 13, 0, 0, TimeSpan.FromHours(1))
            }.Save();

            var rawFirst = await ReadRaw(cs, "acc-1");
            rawFirst.Active.Should().Be("N");
            Convert.ToInt64(rawFirst.Flagged).Should().Be(0L);
            rawFirst.OpenedOn.Should().Be("20240301");
            Convert.ToInt64(rawFirst.CreatedMs).Should().Be(1709281800000L);

            var rawThird = await ReadRaw(cs, "acc-3");
            rawThird.Active.Should().Be("Y");
            Convert.ToInt64(rawThird.Flagged).Should().Be(-1L);
            rawThird.OpenedOn.Should().Be("20240315");
            Convert.ToInt64(rawThird.CreatedMs).Should().Be(1710504000000L);

            // 3. The raw forms read back through Koan.
            var third = (await LegacyAccount.Get("acc-3"))!;
            third.Active.Should().BeTrue();
            third.Flagged.Should().BeTrue();
            third.OpenedOn.Should().Be(new DateOnly(2024, 3, 15));
            third.CreatedAt.Should().Be(new DateTimeOffset(2024, 3, 15, 12, 0, 0, TimeSpan.Zero));

            // 4. Equality over both pairs and ranges over the order-preserving format and the epoch push down.
            var openedCutoff = new DateOnly(2024, 3, 2);
            var createdCutoff = new DateTimeOffset(2024, 3, 2, 0, 0, 0, TimeSpan.Zero);
            await PushdownGuard.NothingFallsBack(host.Services, "DuckDb [Stored] encodings pushdown", async () =>
            {
                (await LegacyAccount.Where(a => a.Active == true)).Select(a => a.Id).Should().Equal("acc-3");
                (await LegacyAccount.Where(a => a.Flagged == false)).Select(a => a.Id)
                    .Should().BeEquivalentTo(["acc-1", "acc-2"]);
                (await LegacyAccount.Where(a => a.OpenedOn > openedCutoff)).Select(a => a.Id)
                    .Should().BeEquivalentTo(["acc-2", "acc-3"]);
                (await LegacyAccount.Where(a => a.CreatedAt > createdCutoff)).Select(a => a.Id)
                    .Should().BeEquivalentTo(["acc-2", "acc-3"]);
            });
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact(DisplayName = "DuckDb Columns: an unrecognized stored value fails with StoredValueException and never leaks the value")]
    public async Task Unrecognized_stored_value_fails_redacted()
    {
        var dbPath = NewDatabasePath();
        var cs = $"Data Source={dbPath}";
        try
        {
            await Seed(cs, $"""
                ('acc-ok', 'Y', 0, '20240301', 1709281800000),
                ('acc-bad', '{UnrecognizedToken}', 0, '20240301', 1709281800000)
                """);

            await using var host = await Boot(cs);
            using var scope = host.Enter();

            (await LegacyAccount.Get("acc-ok"))!.Active.Should().BeTrue();

            var failure = (await FluentActions.Invoking(() => LegacyAccount.Get("acc-bad"))
                .Should().ThrowAsync<StoredValueException>()).Which;

            failure.Code.Should().Be(SchemaInvestigationCodes.StoredValueUnrecognized);
            failure.Message.Should().StartWith(SchemaInvestigationCodes.StoredValueUnrecognized);
            failure.Message.Should().Contain("acc-bad").And.Contain("active");
            failure.RowKey.Should().Be("acc-bad");
            failure.Column.Should().Be("active");
            failure.StoredValue.Should().Be(UnrecognizedToken);

            failure.Message.Should().NotContain(UnrecognizedToken);
            failure.ToString().Should().NotContain(UnrecognizedToken);
            failure.InnerException.Should().NotBeNull();
            failure.InnerException!.InnerException.Should().BeNull(
                "the wrap drops the original chain, whose driver or parse messages can quote the stored text");
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    private static string NewDatabasePath()
        => Path.Combine(Path.GetTempPath(), $"koan-duckdb-stored-{Guid.CreateVersion7():n}.duckdb");

    private static void DeleteDatabase(string dbPath)
    {
        foreach (var suffix in new[] { "", ".wal" })
        {
            var p = dbPath + suffix;
            KoanTestFolder.DeleteDatabase(p);
        }
    }

    private static async Task Seed(string cs, string values)
    {
        await using var conn = new DuckDBConnection(cs);
        await conn.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            CREATE TABLE {TableName} (
                id VARCHAR PRIMARY KEY,
                active VARCHAR NOT NULL,
                flagged INTEGER NOT NULL,
                opened_on VARCHAR NOT NULL,
                created_at BIGINT NOT NULL
            );
            INSERT INTO {TableName} (id, active, flagged, opened_on, created_at) VALUES
            {values};
            """;
        await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static Task<IntegrationHost> Boot(string cs)
        => KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                [$"Koan:Data:Sources:{SourceName}:Adapter"] = "duckdb",
                [$"Koan:Data:Sources:{SourceName}:ConnectionString"] = cs,
                [$"Koan:Data:Sources:{SourceName}:StorageLifecycle"] = StorageLifecycle.External.ToString(),
                [$"Koan:Data:Sources:{SourceName}:Access"] = DataSourceAccess.ReadWrite.ToString()
            })
            .ConfigureServices(services => services.AddKoan())
            .Start(TestContext.Current.CancellationToken);

    private static async Task<RawRow> ReadRaw(string cs, string id)
    {
        await using var conn = new DuckDBConnection(cs);
        await conn.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT active, flagged, opened_on, created_at FROM {TableName} WHERE id = $id";
        cmd.Parameters.Add(new DuckDBParameter("id", id));
        await using var reader = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        (await reader.ReadAsync(TestContext.Current.CancellationToken)).Should().BeTrue($"row {id} exists");
        return new RawRow(reader.GetString(0), reader.GetValue(1), reader.GetString(2), reader.GetValue(3));
    }

    private sealed record RawRow(string Active, object Flagged, string OpenedOn, object CreatedMs);

    [DataSource(SourceName)]
    [Storage(Name = TableName, Layout = StorageLayout.Columns)]
    private sealed class LegacyAccount : Entity
    {
        [Stored(True = "Y", False = "N")]
        public bool Active { get; set; }

        [Stored(True = "-1", False = "0")]
        public bool Flagged { get; set; }

        [Stored(Format = "yyyyMMdd")]
        public DateOnly OpenedOn { get; set; }

        [Stored(Epoch = StoredEpoch.Milliseconds)]
        public DateTimeOffset CreatedAt { get; set; }
    }
}
