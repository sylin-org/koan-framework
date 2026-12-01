using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Sources;
using Koan.Data.AdapterSurface.TestKit;
using Microsoft.Data.SqlClient;

namespace Koan.Data.Connector.SqlServer.Tests.Specs.Columns;

/// <summary>
/// SQL Server declared encodings (DATA-0183, T3b; certified only by the Docker lane): a <c>char(1)</c> <c>'Y'/'N'</c>
/// boolean pair, a <c>char(10)</c> code whose trailing pad is not part of the value (<c>Trim</c>), and a naive
/// <c>datetime2</c> wall time read as a <see cref="DateTimeOffset"/> in a declared <c>Zone</c>. Each seeded row hydrates
/// to its literal and Koan writes back the foreign writer's raw form.
/// </summary>
public sealed class SqlServerStoredEncodingsSpec(SqlServerFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<SqlServerFixture>(fixture, output)
{
    private const string TableName = "sqlserver_stored_branches";
    private const string ParisZone = "Europe/Paris";

    [Fact(DisplayName = "SQL Server Columns: char(1) bool pair, char(n) Trim and naive datetime2 with Zone round-trip raw forms")]
    public async Task Declared_encodings_hydrate_and_write_back_raw_forms()
    {
        RequireBackingStore();

        await using (var conn = new SqlConnection(Fixture.ConnectionString))
        {
            await conn.OpenAsync(TestContext.Current.CancellationToken);
            await using var cmd = new SqlCommand($"""
                DROP TABLE IF EXISTS [dbo].[{TableName}];
                CREATE TABLE [dbo].[{TableName}] (
                    [id] nvarchar(64) NOT NULL PRIMARY KEY,
                    [active] char(1) NOT NULL,
                    [code] char(10) NOT NULL,
                    [opened_at] datetime2 NOT NULL
                );
                INSERT INTO [dbo].[{TableName}] ([id], [active], [code], [opened_at]) VALUES
                    (N'br-1', 'Y', 'ABC', '2024-03-01T10:00:00'),
                    (N'br-2', 'N', 'XYZ', '2024-07-01T14:00:00');
                """, conn);
            await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var host = await BootAsync(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Data:Sources:SsStored:Adapter"] = "sqlserver",
            ["Koan:Data:Sources:SsStored:ConnectionString"] = Fixture.ConnectionString,
            ["Koan:Data:Sources:SsStored:StorageLifecycle"] = StorageLifecycle.External.ToString(),
            ["Koan:Data:Sources:SsStored:Access"] = DataSourceAccess.ReadWrite.ToString()
        });

        using (EntityContext.Source("SsStored"))
        {
            // 1. The foreign writer's forms hydrate to their literals.
            var winter = (await StoredBranch.Get("br-1"))!;
            winter.Should().NotBeNull();
            winter.Active.Should().BeTrue();
            winter.Code.Should().Be("ABC");
            winter.OpenedAt.Should().Be(new DateTimeOffset(2024, 3, 1, 10, 0, 0, TimeSpan.FromHours(1)));
            winter.OpenedAt.Offset.Should().Be(TimeSpan.FromHours(1), "Paris is on standard time in March before the change");

            var summer = (await StoredBranch.Get("br-2"))!;
            summer.Active.Should().BeFalse();
            summer.Code.Should().Be("XYZ");
            summer.OpenedAt.Offset.Should().Be(TimeSpan.FromHours(2), "Paris is on summer time in July");

            // 2. Koan writes the raw forms back.
            await new StoredBranch
            {
                Id = "br-3",
                Active = true,
                Code = "QRS",
                OpenedAt = new DateTimeOffset(2024, 7, 1, 12, 0, 0, TimeSpan.Zero)
            }.Save();

            await using (var conn = new SqlConnection(Fixture.ConnectionString))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                await using var cmd = new SqlCommand(
                    $"SELECT [active], [code], [opened_at] FROM [dbo].[{TableName}] WHERE [id] = @id", conn);
                cmd.Parameters.AddWithValue("@id", "br-3");
                await using var reader = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
                (await reader.ReadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
                reader.GetString(0).Should().Be("Y");
                reader.GetString(1).TrimEnd().Should().Be("QRS");
                reader.GetDateTime(2).Should().Be(new DateTime(2024, 7, 1, 14, 0, 0),
                    "the Paris wall time of 12:00Z in July is stored without an offset");
            }

            // 3. The raw forms read back through Koan; the bool pair and the zone compare by equality in the store.
            var third = (await StoredBranch.Get("br-3"))!;
            third.Active.Should().BeTrue();
            third.Code.Should().Be("QRS");
            third.OpenedAt.Should().Be(new DateTimeOffset(2024, 7, 1, 14, 0, 0, TimeSpan.FromHours(2)));

            var opened = new DateTimeOffset(2024, 3, 1, 9, 0, 0, TimeSpan.Zero);
            await PushdownGuard.NothingFallsBack(host.Services, "SQL Server [Stored] encodings pushdown", async () =>
            {
                (await StoredBranch.Where(b => b.Active == true)).Select(b => b.Id).Should().BeEquivalentTo(["br-1", "br-3"]);
                (await StoredBranch.Where(b => b.OpenedAt == opened)).Select(b => b.Id).Should().Equal("br-1");
                (await StoredBranch.Where(b => b.Code.StartsWith("XY"))).Select(b => b.Id).Should().Equal("br-2");
            });
        }
    }

    [Storage(Name = TableName, Layout = StorageLayout.Columns)]
    private sealed class StoredBranch : Entity
    {
        [Stored(True = "Y", False = "N")]
        public bool Active { get; set; }

        [Stored(Trim = true)]
        public string Code { get; set; } = "";

        [Stored(Zone = ParisZone)]
        public DateTimeOffset OpenedAt { get; set; }
    }
}
