using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Sources;
using Koan.Data.AdapterSurface.TestKit;
using Npgsql;

namespace Koan.Data.Connector.Postgres.Tests.Specs.Columns;

/// <summary>
/// Postgres declared encodings (DATA-0183, T3b; certified only by the Docker lane): a <c>char(1)</c> <c>'Y'/'N'</c>
/// boolean pair, a <c>char(10)</c> code whose trailing pad is not part of the value (<c>Trim</c>), and a naive
/// <c>timestamp</c> wall time read as a <see cref="DateTimeOffset"/> in a declared <c>Zone</c>. Each seeded row hydrates
/// to its literal and Koan writes back the foreign writer's raw form.
/// </summary>
public sealed class PostgresStoredEncodingsSpec(PostgresFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<PostgresFixture>(fixture, output)
{
    private const string TableName = "legacy_stored_branches";
    private const string ParisZone = "Europe/Paris";

    [Fact(DisplayName = "Postgres Columns: char(1) bool pair, char(n) Trim and naive timestamp with Zone round-trip raw forms")]
    public async Task Declared_encodings_hydrate_and_write_back_raw_forms()
    {
        RequireBackingStore();

        await using (var conn = new NpgsqlConnection(Fixture.ConnectionString))
        {
            await conn.OpenAsync(TestContext.Current.CancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                DROP TABLE IF EXISTS {TableName};
                CREATE TABLE {TableName} (
                    id text PRIMARY KEY,
                    active char(1) NOT NULL,
                    code char(10) NOT NULL,
                    opened_at timestamp NOT NULL
                );
                INSERT INTO {TableName} (id, active, code, opened_at) VALUES
                    ('br-1', 'Y', 'ABC', '2024-03-01 10:00:00'),
                    ('br-2', 'N', 'XYZ', '2024-07-01 14:00:00');
                """;
            await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var host = await BootAsync(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Data:Sources:LegacyStored:Adapter"] = "postgres",
            ["Koan:Data:Sources:LegacyStored:ConnectionString"] = Fixture.ConnectionString,
            ["Koan:Data:Sources:LegacyStored:StorageLifecycle"] = StorageLifecycle.External.ToString(),
            ["Koan:Data:Sources:LegacyStored:Access"] = DataSourceAccess.ReadWrite.ToString()
        });

        using (EntityContext.Source("LegacyStored"))
        {
            // 1. The foreign writer's forms hydrate to their literals.
            var winter = (await LegacyBranch.Get("br-1"))!;
            winter.Should().NotBeNull();
            winter.Active.Should().BeTrue();
            winter.Code.Should().Be("ABC");
            winter.OpenedAt.Should().Be(new DateTimeOffset(2024, 3, 1, 10, 0, 0, TimeSpan.FromHours(1)));
            winter.OpenedAt.Offset.Should().Be(TimeSpan.FromHours(1), "Paris is on standard time in March before the change");

            var summer = (await LegacyBranch.Get("br-2"))!;
            summer.Active.Should().BeFalse();
            summer.Code.Should().Be("XYZ");
            summer.OpenedAt.Offset.Should().Be(TimeSpan.FromHours(2), "Paris is on summer time in July");

            // 2. Koan writes the raw forms back.
            await new LegacyBranch
            {
                Id = "br-3",
                Active = true,
                Code = "QRS",
                OpenedAt = new DateTimeOffset(2024, 7, 1, 12, 0, 0, TimeSpan.Zero)
            }.Save();

            await using (var conn = new NpgsqlConnection(Fixture.ConnectionString))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"SELECT active, code, opened_at FROM {TableName} WHERE id = @id";
                cmd.Parameters.AddWithValue("id", "br-3");
                await using var reader = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
                (await reader.ReadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
                reader.GetValue(0).ToString().Should().Be("Y");
                reader.GetValue(1).ToString()!.TrimEnd().Should().Be("QRS");
                reader.GetDateTime(2).Should().Be(new DateTime(2024, 7, 1, 14, 0, 0),
                    "the Paris wall time of 12:00Z in July is stored without an offset");
            }

            // 3. The raw forms read back through Koan; the bool pair and the zone compare by equality in the store.
            var third = (await LegacyBranch.Get("br-3"))!;
            third.Active.Should().BeTrue();
            third.Code.Should().Be("QRS");
            third.OpenedAt.Should().Be(new DateTimeOffset(2024, 7, 1, 14, 0, 0, TimeSpan.FromHours(2)));

            var opened = new DateTimeOffset(2024, 3, 1, 9, 0, 0, TimeSpan.Zero);
            await PushdownGuard.NothingFallsBack(host.Services, "Postgres [Stored] encodings pushdown", async () =>
            {
                (await LegacyBranch.Where(b => b.Active == true)).Select(b => b.Id).Should().BeEquivalentTo(["br-1", "br-3"]);
                (await LegacyBranch.Where(b => b.OpenedAt == opened)).Select(b => b.Id).Should().Equal("br-1");
                (await LegacyBranch.Where(b => b.Code.StartsWith("XY"))).Select(b => b.Id).Should().Equal("br-2");
            });
        }
    }

    [Storage(Name = TableName, Layout = StorageLayout.Columns)]
    private sealed class LegacyBranch : Entity
    {
        [Stored(True = "Y", False = "N")]
        public bool Active { get; set; }

        [Stored(Trim = true)]
        public string Code { get; set; } = "";

        [Stored(Zone = ParisZone)]
        public DateTimeOffset OpenedAt { get; set; }
    }
}
